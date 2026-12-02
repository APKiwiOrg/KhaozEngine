#include "pipeline_diagnostic_json.hpp"
#include "gpu/dispatch.hpp"

#include <algorithm>
#include <optional>

namespace khaoz::vulkan {
namespace {

constexpr char hex[] = "0123456789abcdef";

bool is_hex(char value) {
    return (value >= '0' && value <= '9') || (value >= 'A' && value <= 'F') || (value >= 'a' && value <= 'f');
}

class witness_parser {
  public:
    explicit witness_parser(std::string_view document) : remaining_(document) {}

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
                if (!flags || flags->find('\\') != std::string_view::npos || flags->size() > 16384 || compiler_flags_)
                    return false;
                compiler_flags_ = static_cast<uint32_t>(flags->size());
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

pipeline_witness read_pipeline_witness(const khaoz_gpu_pipeline_witness_desc& witness) {
    constexpr uint32_t maximum_bytes = 32768;
    if (witness.json_bytes == 0 || witness.json_bytes > maximum_bytes)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET,
                    "Construction identity exceeds the retained byte budget");
    gpu::require_data(witness.json, witness.json_bytes);
    const auto text = std::as_bytes(std::span{witness.json, witness.json_bytes});
    // The ABI provides UTF-8 bytes, and char may inspect any object representation.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    const std::string_view json{reinterpret_cast<const char*>(text.data()), text.size()};
    const auto flags = witness_parser{json}.parse();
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

} // namespace khaoz::vulkan
