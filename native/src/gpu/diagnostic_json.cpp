#include "diagnostic_json.hpp"
#include "gpu/dispatch.hpp"

#include <algorithm>
#include <optional>

namespace khaoz::gpu {
namespace {

constexpr char hex[] = "0123456789abcdef";

bool is_hex(char value) {
    return (value >= '0' && value <= '9') || (value >= 'A' && value <= 'F') || (value >= 'a' && value <= 'f');
}

std::optional<uint32_t> take_code_unit(std::string_view& text) {
    if (text.size() < 4)
        return std::nullopt;
    uint32_t value{};
    const auto* first = text.data();
    const auto* last = first + 4;
    const auto parsed = std::from_chars(first, last, value, 16);
    if (parsed.ec != std::errc{} || parsed.ptr != last)
        return std::nullopt;
    text.remove_prefix(4);
    return value;
}

std::optional<uint32_t> escaped_utf8_width(std::string_view& text) {
    if (text.empty())
        return std::nullopt;
    const auto escape = text.front();
    text.remove_prefix(1);
    if (escape != 'u')
        return 1;
    const auto first = take_code_unit(text);
    if (!first || (*first >= 0xdc00u && *first <= 0xdfffu))
        return std::nullopt;
    if (*first >= 0xd800u && *first <= 0xdbffu) {
        if (!text.starts_with("\\u"))
            return std::nullopt;
        text.remove_prefix(2);
        const auto second = take_code_unit(text);
        return second && *second >= 0xdc00u && *second <= 0xdfffu ? std::optional<uint32_t>{4} : std::nullopt;
    }
    if (*first <= 0x7fu)
        return 1;
    return *first <= 0x7ffu ? 2u : 3u;
}

std::optional<uint32_t> flag_utf8_bytes(std::string_view text, witness_flag_encoding encoding) {
    constexpr uint32_t maximum = 16384;
    if (encoding == witness_flag_encoding::literal) {
        if (text.size() > maximum || text.find('\\') != std::string_view::npos)
            return std::nullopt;
        return static_cast<uint32_t>(text.size());
    }
    uint32_t size{};
    while (!text.empty()) {
        const auto character = text.front();
        text.remove_prefix(1);
        const auto bytes = character == '\\' ? escaped_utf8_width(text) : std::optional<uint32_t>{1};
        if (!bytes || *bytes > maximum - size)
            return std::nullopt;
        size += *bytes;
    }
    return size;
}

class witness_parser {
  public:
    witness_parser(std::string_view document, witness_flag_encoding encoding)
        : remaining_(document), encoding_(encoding) {}

    std::optional<uint32_t> parse() {
        if (!take('{') || !object(0) || !remaining_.empty())
            return std::nullopt;
        return compiler_flags_;
    }

  private:
    bool take(char value) {
        if (remaining_.empty() || remaining_.front() != value)
            return false;
        remaining_.remove_prefix(1);
        return true;
    }

    std::optional<std::string_view> string() {
        if (!take('"'))
            return std::nullopt;
        const auto start = remaining_;
        while (!remaining_.empty()) {
            const auto character = remaining_.front();
            const auto offset = start.size() - remaining_.size();
            remaining_.remove_prefix(1);
            if (character == '"')
                return start.substr(0, offset);
            if (static_cast<unsigned char>(character) < 32)
                return std::nullopt;
            if (character != '\\')
                continue;
            if (remaining_.empty())
                return std::nullopt;
            const auto escape = remaining_.front();
            remaining_.remove_prefix(1);
            if (escape == 'u') {
                if (remaining_.size() < 4 || !std::ranges::all_of(remaining_.substr(0, 4), is_hex))
                    return std::nullopt;
                remaining_.remove_prefix(4);
            } else if (std::string_view{"\"\\/bfnrt"}.find(escape) == std::string_view::npos) {
                return std::nullopt;
            }
        }
        return std::nullopt;
    }

    bool object(unsigned depth) {
        if (take('}'))
            return true;
        do {
            const auto key = string();
            if (!key || key->find('\\') != std::string_view::npos || !take(':'))
                return false;
            if (depth == 0 && *key == "CompilerFlags") {
                const auto flags = string();
                if (!flags || compiler_flags_)
                    return false;
                compiler_flags_ = flag_utf8_bytes(*flags, encoding_);
                if (!compiler_flags_)
                    return false;
            } else if (!value(depth + 1)) {
                return false;
            }
        } while (take(','));
        return take('}');
    }

    bool value(unsigned depth) {
        if (depth > 8 || remaining_.empty())
            return false;
        if (take('{'))
            return object(depth);
        if (take('[')) {
            if (take(']'))
                return true;
            do {
                if (!value(depth + 1))
                    return false;
            } while (take(','));
            return take(']');
        }
        if (remaining_.front() == '"')
            return string().has_value();
        if (remaining_.starts_with("null")) {
            remaining_.remove_prefix(4);
            return true;
        }
        if (take('0'))
            return true;
        uint32_t number{};
        const auto* start = remaining_.data();
        const auto* end = start + remaining_.size();
        const auto parsed = std::from_chars(start, end, number);
        if (parsed.ec != std::errc{})
            return false;
        remaining_.remove_prefix(static_cast<size_t>(parsed.ptr - start));
        return true;
    }

    std::string_view remaining_;
    witness_flag_encoding encoding_;
    std::optional<uint32_t> compiler_flags_;
};

} // namespace

bool diagnostic_utf8(std::string_view text) noexcept {
    uint32_t remaining{};
    uint32_t codepoint{};
    uint32_t minimum{};
    for (const unsigned char character : text) {
        if (remaining != 0) {
            if ((character & 0xc0u) != 0x80u)
                return false;
            codepoint = (codepoint << 6u) | (character & 0x3fu);
            if (--remaining == 0 &&
                (codepoint < minimum || codepoint > 0x10ffffu || (codepoint >= 0xd800u && codepoint <= 0xdfffu)))
                return false;
        } else if (character >= 0xf0u && character <= 0xf4u) {
            remaining = 3;
            codepoint = character & 0x07u;
            minimum = 0x10000u;
        } else if (character >= 0xe0u && character <= 0xefu) {
            remaining = 2;
            codepoint = character & 0x0fu;
            minimum = 0x800u;
        } else if (character >= 0xc2u && character <= 0xdfu) {
            remaining = 1;
            codepoint = character & 0x1fu;
            minimum = 0x80u;
        } else if (character >= 0x80u) {
            return false;
        }
    }
    return remaining == 0;
}

pipeline_witness read_pipeline_witness(const khaoz_gpu_pipeline_witness_desc& witness, witness_flag_encoding encoding) {
    constexpr uint32_t maximum_bytes = 32768;
    if (witness.json_bytes == 0 || witness.json_bytes > maximum_bytes)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET,
                    "Construction identity exceeds the retained byte budget");
    gpu::require_data(witness.json, witness.json_bytes);
    const auto text = std::as_bytes(std::span{witness.json, witness.json_bytes});
    // The ABI provides UTF-8 bytes, and char may inspect any object representation.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    const std::string_view json{reinterpret_cast<const char*>(text.data()), text.size()};
    const auto flags = witness_parser{json, encoding}.parse();
    if (!flags || !diagnostic_utf8(json))
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid construction identity");
    return {std::string{json}, *flags};
}

void diagnostic_json::append(std::string_view value) {
    const auto remaining = capacity_ - bytes_.size();
    if (suffix_ > remaining || value.size() > remaining - suffix_)
        throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_LIMIT_EXCEEDED};
    bytes_.insert(bytes_.end(), value.begin(), value.end());
}

void diagnostic_json::quote(std::string_view value) {
    append("\"");
    for (const char character : value) {
        const auto byte = static_cast<unsigned char>(character);
        if (character == '"' || character == '\\') {
            const std::array escaped{'\\', character};
            append({escaped.data(), escaped.size()});
        } else if (byte < 32) {
            const std::array escaped{'\\', 'u', '0', '0', hex[byte >> 4u], hex[byte & 0x0fu]};
            append({escaped.data(), escaped.size()});
        } else {
            append({&character, 1});
        }
    }
    append("\"");
}

} // namespace khaoz::gpu
