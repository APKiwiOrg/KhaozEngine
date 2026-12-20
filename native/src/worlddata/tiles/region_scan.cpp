#include "region_scan.hpp"

#include "abi/utf8.hpp"
#include "manifest_input.hpp"

#include <algorithm>
#include <array>
#include <bitset>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <span>
#include <system_error>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

struct failed final : std::exception {};

enum class token : std::uint8_t {
    none,
    start_object,
    end_object,
    start_array,
    end_array,
    name,
    string,
    number,
    null,
    boolean,
    end
};

constexpr bool one_of(char value, std::string_view set) { return set.find(value) != std::string_view::npos; }
constexpr bool is_digit(char value) { return value >= '0' && value <= '9'; }

// Utf8JsonReader over one final block with the region read options: comments skipped, trailing commas
// allowed and 64 levels. A failure belongs to the read that would have produced the next token.
class token_reader {
  public:
    explicit token_reader(std::string_view text) : text_(text) {}

    [[nodiscard]] std::string_view text() const { return value_; }
    [[nodiscard]] bool escaped() const { return escaped_; }
    [[nodiscard]] std::size_t depth() const { return depth_; }

    token read() {
        skip_trivia();
        if (pos_ == text_.size()) {
            if (depth_ != 0 || last_ == token::none)
                throw failed{};
            return token::end;
        }
        const char marker = text_[pos_];
        if (last_ == token::none || last_ == token::name)
            return value(marker);
        if (last_ == token::start_object)
            return marker == '}' ? close(marker) : name(marker);
        if (last_ == token::start_array)
            return marker == ']' ? close(marker) : value(marker);
        if (depth_ == 0)
            throw failed{};
        if (marker == '}' || marker == ']')
            return close(marker);
        if (marker != ',')
            throw failed{};
        ++pos_;
        skip_trivia();
        if (pos_ == text_.size())
            throw failed{};
        const char next = text_[pos_];
        if (objects_[depth_ - 1])
            return next == '}' ? close(next) : name(next);
        return next == ']' ? close(next) : value(next);
    }

  private:
    void skip_spaces() {
        while (pos_ < text_.size() && one_of(text_[pos_], " \t\r\n"))
            ++pos_;
    }

    void skip_trivia() {
        for (skip_spaces(); pos_ < text_.size() && text_[pos_] == '/'; skip_spaces())
            skip_comment();
    }

    void skip_comment() {
        const auto body = text_.substr(pos_ + 1);
        if (body.starts_with('*')) {
            const auto end = body.find("*/", 1);
            if (end == std::string_view::npos)
                throw failed{};
            pos_ += end + 3;
            return;
        }
        if (!body.starts_with('/'))
            throw failed{};
        const auto end = body.find_first_of("\r\n", 1);
        const auto line = body.substr(1, end == std::string_view::npos ? end : end - 1);
        // The reader refuses U+2028 and U+2029 inside a line comment.
        if (line.find("\xE2\x80\xA8") != std::string_view::npos || line.find("\xE2\x80\xA9") != std::string_view::npos)
            throw failed{};
        if (end == std::string_view::npos) {
            pos_ = text_.size();
            return;
        }
        pos_ += end + 2;
        if (body[end] == '\r' && pos_ < text_.size() && text_[pos_] == '\n')
            ++pos_;
    }

    token value(char marker) {
        if (marker == '"') {
            string();
            return last_ = token::string;
        }
        if (marker == '{' || marker == '[') {
            if (depth_ == objects_.size())
                throw failed{};
            objects_[depth_++] = marker == '{';
            ++pos_;
            return last_ = marker == '{' ? token::start_object : token::start_array;
        }
        if (marker == '-' || is_digit(marker)) {
            number();
            return last_ = token::number;
        }
        if (literal("null"))
            return last_ = token::null;
        if (literal("true") || literal("false"))
            return last_ = token::boolean;
        throw failed{};
    }

    token name(char marker) {
        if (marker != '"')
            throw failed{};
        string();
        // Only whitespace may sit between a name and its colon. A comment there is a failure.
        skip_spaces();
        if (pos_ == text_.size() || text_[pos_] != ':')
            throw failed{};
        ++pos_;
        return last_ = token::name;
    }

    token close(char marker) {
        const bool object = marker == '}';
        if (depth_ == 0 || objects_[depth_ - 1] != object)
            throw failed{};
        --depth_;
        ++pos_;
        return last_ = object ? token::end_object : token::end_array;
    }

    bool literal(std::string_view word) {
        if (!text_.substr(pos_).starts_with(word))
            return false;
        pos_ += word.size();
        return true;
    }

    void string() {
        const auto start = ++pos_;
        escaped_ = false;
        for (;; ++pos_) {
            if (pos_ == text_.size())
                throw failed{};
            const auto unit = static_cast<unsigned char>(text_[pos_]);
            if (unit == '"')
                break;
            if (unit < 0x20)
                throw failed{};
            if (unit != '\\')
                continue;
            escaped_ = true;
            ++pos_;
            if (pos_ == text_.size() || !one_of(text_[pos_], "\"\\/bfnrtu"))
                throw failed{};
            if (text_[pos_] != 'u')
                continue;
            const auto digits = text_.substr(pos_ + 1, 4);
            if (digits.size() != 4 || digits.find_first_not_of("0123456789abcdefABCDEF") != std::string_view::npos)
                throw failed{};
            pos_ += 4;
        }
        value_ = text_.substr(start, pos_ - start);
        ++pos_;
    }

    void number() {
        const auto start = pos_;
        const auto at = [&](char wanted) { return pos_ < text_.size() && text_[pos_] == wanted; };
        const auto digits = [&] {
            if (pos_ == text_.size() || !is_digit(text_[pos_]))
                throw failed{};
            while (pos_ < text_.size() && is_digit(text_[pos_]))
                ++pos_;
        };
        if (at('-'))
            ++pos_;
        if (at('0'))
            ++pos_;
        else
            digits();
        if (at('.')) {
            ++pos_;
            digits();
        }
        if (at('e') || at('E')) {
            ++pos_;
            if (at('+') || at('-'))
                ++pos_;
            digits();
        }
        // A number inside a container must be followed by a delimiter, so the end of the input fails it there.
        if (pos_ == text_.size() ? depth_ != 0 : !one_of(text_[pos_], ",}] \n\r\t/"))
            throw failed{};
        value_ = text_.substr(start, pos_ - start);
    }

    std::string_view text_;
    std::string_view value_;
    std::size_t pos_ = 0;
    std::size_t depth_ = 0;
    std::bitset<64> objects_;
    token last_ = token::none;
    bool escaped_ = false;
};

void append_scalar(std::string& text, std::uint32_t scalar) {
    const auto unit = [&](std::uint32_t bits) { text.push_back(static_cast<char>(bits)); };
    if (scalar < 0x80U) {
        unit(scalar);
    } else if (scalar < 0x800U) {
        unit(0xC0U | (scalar >> 6U));
        unit(0x80U | (scalar & 0x3FU));
    } else if (scalar < 0x10000U) {
        unit(0xE0U | (scalar >> 12U));
        unit(0x80U | ((scalar >> 6U) & 0x3FU));
        unit(0x80U | (scalar & 0x3FU));
    } else {
        unit(0xF0U | (scalar >> 18U));
        unit(0x80U | ((scalar >> 12U) & 0x3FU));
        unit(0x80U | ((scalar >> 6U) & 0x3FU));
        unit(0x80U | (scalar & 0x3FU));
    }
}

std::uint32_t hex_unit(std::string_view digits) {
    std::uint32_t unit = 0;
    for (const char digit : digits) {
        const auto code = static_cast<std::uint32_t>(static_cast<unsigned char>(digit));
        unit = unit * 16U + (is_digit(digit) ? code - std::uint32_t{'0'} : (code | 0x20U) - std::uint32_t{'a'} + 10U);
    }
    return unit;
}

// The reader has checked each escape's form. Decoding still fails on an unpaired surrogate.
std::string unescape(std::string_view raw) {
    std::string text;
    text.reserve(raw.size());
    for (std::size_t i = 0; i < raw.size(); ++i) {
        if (raw[i] != '\\') {
            text.push_back(raw[i]);
            continue;
        }
        const char kind = raw[++i];
        if (kind != 'u') {
            constexpr std::string_view names = "bfnrt";
            const auto control = names.find(kind);
            text.push_back(control == std::string_view::npos ? kind : "\b\f\n\r\t"[control]);
            continue;
        }
        auto scalar = hex_unit(raw.substr(i + 1, 4));
        i += 4;
        if (scalar >= 0xD800U && scalar <= 0xDFFFU) {
            if (scalar >= 0xDC00U || !raw.substr(i + 1).starts_with("\\u"))
                throw failed{};
            const auto low = hex_unit(raw.substr(i + 3, 4));
            if (low < 0xDC00U || low > 0xDFFFU)
                throw failed{};
            scalar = 0x10000U + ((scalar - 0xD800U) << 10U) + (low - 0xDC00U);
            i += 6;
        }
        append_scalar(text, scalar);
    }
    return text;
}

struct utf8_step {
    std::size_t length;
    bool well_formed;
};

utf8_step next_utf8(std::string_view bytes) {
    const auto at = [&](std::size_t i) { return i < bytes.size() ? static_cast<unsigned char>(bytes[i]) : 0U; };
    const unsigned lead = at(0);
    if (lead < 0x80U)
        return {1, true};
    if (lead < 0xC2U || lead > 0xF4U)
        return {1, false};
    const unsigned low = lead == 0xE0U ? 0xA0U : lead == 0xF0U ? 0x90U : 0x80U;
    const unsigned high = lead == 0xEDU ? 0x9FU : lead == 0xF4U ? 0x8FU : 0xBFU;
    if (at(1) < low || at(1) > high)
        return {1, false};
    const std::size_t length = lead < 0xE0U ? 2 : lead < 0xF0U ? 3 : 4;
    for (std::size_t i = 2; i < length; ++i)
        if (at(i) < 0x80U || at(i) > 0xBFU)
            return {i, false};
    return {length, true};
}

// Encoding.UTF8.GetString, which the serializer uses for path names, turns each maximal ill-formed
// subsequence into one U+FFFD.
std::string dotnet_text(std::string_view bytes) {
    std::string text;
    text.reserve(bytes.size());
    while (!bytes.empty()) {
        const auto step = next_utf8(bytes);
        text.append(step.well_formed ? bytes.substr(0, step.length) : std::string_view("\xEF\xBF\xBD"));
        bytes.remove_prefix(step.length);
    }
    return text;
}

enum class shape : std::uint8_t { i32, i64, text, tags, planes, objects, markers };

struct member_shape {
    std::string_view key;
    shape kind;
};

constexpr std::array region_members{member_shape{"rx", shape::i32}, member_shape{"rz", shape::i32},
                                    member_shape{"planes", shape::planes}, member_shape{"objects", shape::objects},
                                    member_shape{"markers", shape::markers}};
constexpr std::array plane_members{
    member_shape{"heights", shape::text},         member_shape{"underlay", shape::text},
    member_shape{"overlay", shape::text},         member_shape{"overlayshape", shape::text},
    member_shape{"overlayrotation", shape::text}, member_shape{"settings", shape::text}};
constexpr std::array object_members{member_shape{"id", shape::i64},    member_shape{"archetypeid", shape::text},
                                    member_shape{"x", shape::i32},     member_shape{"z", shape::i32},
                                    member_shape{"plane", shape::i32}, member_shape{"rotation", shape::i32},
                                    member_shape{"tags", shape::tags}};
constexpr std::array marker_members{member_shape{"name", shape::text}, member_shape{"x", shape::i32},
                                    member_shape{"z", shape::i32}, member_shape{"plane", shape::i32},
                                    member_shape{"tags", shape::tags}};

// Follows the serializer through the region DTO in token order. Mapped members convert as they are reached
// and other members are skipped unread, so the path is the one its read stack holds at the first failure.
class region_walk {
  public:
    explicit region_walk(std::string_view text) : reader_(text) {}

    region_reading follow() {
        region_reading reading;
        try {
            const auto root = reader_.read();
            if (root != token::null)
                object(root, region_members);
            reader_.read();
            reading.unread = std::move(unread_);
        } catch (const failed&) {
            reading.failure = std::move(path_);
        }
        return reading;
    }

  private:
    void object(token first, std::span<const member_shape> members) {
        if (first != token::start_object)
            throw failed{};
        const auto parent = path_.size();
        while (reader_.read() != token::end_object) {
            const auto name = reader_.escaped() ? unescape(reader_.text()) : std::string(reader_.text());
            const auto shown = dotnet_text(name);
            const bool quoted = shown.find_first_of(". '/\"[]()\t\n\r\f\b\\") != std::string::npos ||
                                shown.find("\xC2\x85") != std::string::npos ||
                                shown.find("\xE2\x80\xA8") != std::string::npos ||
                                shown.find("\xE2\x80\xA9") != std::string::npos;
            path_.append(quoted ? "['" : ".").append(shown).append(quoted ? "']" : "");
            const auto key = abi::valid_utf8(name) ? folded_member_name(name) : std::string{};
            const auto member = std::ranges::find(members, std::string_view(key), &member_shape::key);
            if (member == members.end()) {
                unread_.push_back(reader_.text());
                skip();
            } else {
                value(member->kind);
            }
            path_.resize(parent);
        }
    }

    void skip() {
        const auto outer = reader_.depth();
        do {
            const auto kind = reader_.read();
            if (kind == token::name || kind == token::string)
                unread_.push_back(reader_.text());
        } while (reader_.depth() > outer);
    }

    void value(shape kind) {
        const auto first = reader_.read();
        switch (kind) {
        case shape::i32:
            return integer<std::int32_t>(first);
        case shape::i64:
            return integer<std::int64_t>(first);
        case shape::text:
            return text(first);
        case shape::tags:
            return list(first, [&](token item) { text(item); });
        case shape::planes:
            return rows(first, plane_members);
        case shape::objects:
            return rows(first, object_members);
        case shape::markers:
            return rows(first, marker_members);
        }
    }

    void rows(token first, std::span<const member_shape> members) {
        list(first, [&](token item) {
            if (item != token::null)
                object(item, members);
        });
    }

    template <class Element> void list(token first, const Element& element) {
        if (first == token::null)
            return;
        if (first != token::start_array)
            throw failed{};
        const auto parent = path_.size();
        for (std::size_t count = 0;; ++count) {
            path_.resize(parent);
            path_.append("[").append(std::to_string(count)).append("]");
            const auto item = reader_.read();
            if (item == token::end_array)
                break;
            element(item);
        }
        path_.resize(parent);
    }

    template <class Integer> void integer(token first) const {
        if (first != token::number)
            throw failed{};
        Integer parsed{};
        const auto digits = reader_.text();
        const auto [end, error] = std::from_chars(digits.data(), digits.data() + digits.size(), parsed);
        if (error != std::errc{} || end != digits.data() + digits.size())
            throw failed{};
    }

    void text(token first) const {
        if (first == token::null)
            return;
        if (first != token::string)
            throw failed{};
        const bool well_formed =
            reader_.escaped() ? abi::valid_utf8(unescape(reader_.text())) : abi::valid_utf8(reader_.text());
        if (!well_formed)
            throw failed{};
    }

    token_reader reader_;
    std::string path_ = "$";
    std::vector<std::string_view> unread_;
};

} // namespace

region_reading follow_region_reader(std::string_view bytes) { return region_walk(bytes).follow(); }

} // namespace khaoz::worlddata::tiles
