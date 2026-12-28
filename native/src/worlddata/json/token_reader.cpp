#include "token_reader.hpp"

#include "ascii_run.hpp"

#include "abi/utf8.hpp"

#include <algorithm>

namespace khaoz::worlddata::json {
namespace {

constexpr bool one_of(char value, std::string_view set) { return set.find(value) != std::string_view::npos; }
constexpr bool is_digit(char value) { return value >= '0' && value <= '9'; }

} // namespace

token_reader::token_reader(std::string_view text, read_options options) : text_(text), options_(options) {
    if (options_.max_depth == 0)
        options_.max_depth = default_json_depth;
    if (options_.max_depth > objects_.size())
        throw read_error{};
}

token token_reader::read() {
    skip_trivia();
    if (pos_ == text_.size()) {
        if (depth_ != 0 || last_ == token::none)
            throw read_error{};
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
        throw read_error{};
    if (marker == '}' || marker == ']')
        return close(marker);
    // System.Text.Json reports a comma at end of input before advancing past it.
    if (marker != ',' || pos_ + 1 == text_.size())
        throw read_error{};
    ++pos_;
    skip_trivia();
    if (pos_ == text_.size())
        throw read_error{};
    const char next = text_[pos_];
    if (options_.strict && one_of(next, "}]"))
        throw read_error{};
    if (objects_[depth_ - 1])
        return next == '}' ? close(next) : name(next);
    return next == ']' ? close(next) : value(next);
}

void token_reader::skip_spaces() {
    while (pos_ < text_.size() && one_of(text_[pos_], " \t\r\n"))
        ++pos_;
}

void token_reader::skip_trivia() {
    for (skip_spaces(); pos_ < text_.size() && text_[pos_] == '/'; skip_spaces()) {
        if (options_.strict)
            throw read_error{};
        skip_comment();
    }
}

void token_reader::skip_comment() {
    const auto body = text_.substr(pos_ + 1);
    if (body.starts_with('*')) {
        const auto end = body.find("*/", 1);
        if (end == std::string_view::npos)
            throw read_error{};
        pos_ += end + 3;
        return;
    }
    if (!body.starts_with('/'))
        throw read_error{};
    const auto end = body.find_first_of("\r\n", 1);
    const auto line = body.substr(1, end == std::string_view::npos ? end : end - 1);
    // The reader refuses U+2028 and U+2029 inside a line comment.
    if (line.find("\xE2\x80\xA8") != std::string_view::npos || line.find("\xE2\x80\xA9") != std::string_view::npos)
        throw read_error{};
    if (end == std::string_view::npos) {
        pos_ = text_.size();
        return;
    }
    pos_ += end + 2;
    if (body[end] == '\r' && pos_ < text_.size() && text_[pos_] == '\n')
        ++pos_;
}

token token_reader::value(char marker) {
    if (marker == '"') {
        string();
        return last_ = token::string;
    }
    if (marker == '{' || marker == '[') {
        if (depth_ == options_.max_depth)
            throw read_error{};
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
    // System.Text.Json stops at the first byte of a literal that differs.
    const std::string_view word = marker == 'n' ? "null" : marker == 't' ? "true" : marker == 'f' ? "false" : "";
    pos_ += static_cast<std::size_t>(std::ranges::mismatch(word, text_.substr(pos_)).in1 - word.begin());
    throw read_error{};
}

token token_reader::name(char marker) {
    if (marker != '"')
        throw read_error{};
    string();
    // Only whitespace may sit between a name and its colon. A comment there is a failure.
    skip_spaces();
    if (pos_ == text_.size() || text_[pos_] != ':')
        throw read_error{};
    ++pos_;
    return last_ = token::name;
}

token token_reader::close(char marker) {
    const bool object = marker == '}';
    if (depth_ == 0 || objects_[depth_ - 1] != object)
        throw read_error{};
    --depth_;
    ++pos_;
    return last_ = object ? token::end_object : token::end_array;
}

void token_reader::leave(std::size_t end) {
    pos_ = end;
    last_ = objects_[--depth_] ? token::end_object : token::end_array;
}

bool token_reader::literal(std::string_view word) {
    if (!text_.substr(pos_).starts_with(word))
        return false;
    value_ = text_.substr(pos_, word.size());
    pos_ += word.size();
    return true;
}

void token_reader::string() {
    const auto start = ++pos_;
    escaped_ = false;
    fault_ = text_fault::none;
    bool non_ascii = false;
    std::size_t high_end = 0;
    for (;; ++pos_) {
        pos_ += ascii_run(text_.substr(pos_), [](unsigned char unit) {
            return unit >= 0x20U && unit < 0x80U && unit != '"' && unit != '\\';
        });
        if (pos_ == text_.size())
            throw read_error{};
        const auto unit = static_cast<unsigned char>(text_[pos_]);
        if (unit == '"')
            break;
        if (unit < 0x20)
            throw read_error{};
        non_ascii |= unit >= 0x80;
        if (unit != '\\')
            continue;
        escaped_ = true;
        ++pos_;
        if (pos_ == text_.size() || !one_of(text_[pos_], "\"\\/bfnrtu"))
            throw read_error{};
        if (text_[pos_] != 'u')
            continue;
        const auto digits = text_.substr(pos_ + 1, 4);
        const auto wrong = digits.find_first_not_of("0123456789abcdefABCDEF");
        if (digits.size() != 4 || wrong != std::string_view::npos) {
            pos_ += 1 + std::min(wrong, digits.size());
            throw read_error{};
        }
        if (one_of(digits[0], "dD")) {
            if (one_of(digits[1], "89abAB")) {
                if (high_end != 0)
                    fault_ = text_fault::surrogate;
                high_end = pos_ + 4;
            } else if (one_of(digits[1], "cdefCDEF")) {
                if (high_end == 0 || pos_ - high_end != 2)
                    fault_ = text_fault::surrogate;
                high_end = 0;
            }
        }
        pos_ += 4;
    }
    value_ = text_.substr(start, pos_ - start);
    if (high_end != 0)
        fault_ = text_fault::surrogate;
    if (fault_ == text_fault::none && non_ascii && !abi::valid_utf8(value_))
        fault_ = text_fault::utf8;
    ++pos_;
}

void token_reader::number() {
    const auto start = pos_;
    const auto at = [&](char wanted) { return pos_ < text_.size() && text_[pos_] == wanted; };
    const auto digits = [&] {
        if (pos_ == text_.size() || !is_digit(text_[pos_]))
            throw read_error{};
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
    const std::string_view delimiters = options_.strict ? ",}] \n\r\t" : ",}] \n\r\t/";
    if (pos_ == text_.size() ? depth_ != 0 : !one_of(text_[pos_], delimiters))
        throw read_error{};
    value_ = text_.substr(start, pos_ - start);
}

} // namespace khaoz::worlddata::json
