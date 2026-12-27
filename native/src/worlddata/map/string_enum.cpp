#include "string_enum.hpp"

#include "surface_pages.hpp"

#include <algorithm>
#include <charconv>
#include <string>

namespace khaoz::worlddata::map {
namespace {

bool continuation(char byte) noexcept { return (static_cast<unsigned char>(byte) & 0xc0U) == 0x80U; }

// .NET trims by char.IsWhiteSpace, one code point at a time.
std::string_view trim_start(std::string_view text) {
    while (!text.empty()) {
        std::size_t size = 1;
        while (size < text.size() && continuation(text[size]))
            ++size;
        if (!surface_detail::whitespace(text.substr(0, size)))
            break;
        text.remove_prefix(size);
    }
    return text;
}

std::string_view trim_end(std::string_view text) {
    while (!text.empty()) {
        auto start = text.size() - 1;
        while (start > 0 && continuation(text[start]))
            --start;
        if (!surface_detail::whitespace(text.substr(start)))
            break;
        text = text.substr(0, start);
    }
    return text;
}

bool same_name(std::string_view left, std::string_view right) noexcept {
    const auto lower = [](char value) {
        return value >= 'A' && value <= 'Z' ? static_cast<char>(value + ('a' - 'A')) : value;
    };
    return std::ranges::equal(left, right, {}, lower, lower);
}

std::optional<std::int64_t> whole_number(std::string_view text) noexcept {
    if (text.starts_with('+')) {
        text.remove_prefix(1);
        if (text.starts_with('-'))
            return std::nullopt;
    }
    std::int64_t value = 0;
    const auto result = std::from_chars(text.data(), text.data() + text.size(), value);
    if (result.ec != std::errc{} || result.ptr != text.data() + text.size())
        return std::nullopt;
    return value;
}

std::optional<std::int64_t> in_range(std::optional<std::int64_t> value, const enum_type& type) noexcept {
    if (!value || *value < type.minimum || *value > type.maximum)
        return std::nullopt;
    return value;
}

// A list of names joined by commas is combined bit by bit, also for an enum that is no set of flags.
std::optional<std::int64_t> read_names(std::string_view rest, const enum_type& type) {
    std::uint64_t combined = 0;
    do {
        const auto comma = rest.find(',');
        const auto next = comma == std::string_view::npos ? rest : trim_end(rest.substr(0, comma));
        rest = comma == std::string_view::npos ? std::string_view() : trim_start(rest.substr(comma + 1));
        const auto found =
            std::ranges::find_if(type.names, [&](const enum_name& entry) { return same_name(entry.name, next); });
        if (found == type.names.end())
            return std::nullopt;
        combined |= static_cast<std::uint64_t>(found->value);
    } while (!rest.empty());
    return static_cast<std::int64_t>(combined);
}

} // namespace

std::optional<std::int64_t> read_string_enum(const json_value& value, const enum_type& type) {
    switch (value.kind()) {
    case json_kind::number: {
        const auto text = value.number();
        if (type.minimum >= 0 && text.starts_with('-'))
            return std::nullopt;
        return in_range(whole_number(text), type);
    }
    case json_kind::string: {
        const auto decoded = value.string().decoded();
        if (!decoded)
            return std::nullopt;
        const auto text = trim_end(trim_start(*decoded));
        if (text.empty())
            return std::nullopt;
        const bool numeric = (text.front() >= '0' && text.front() <= '9') || text.front() == '+' || text.front() == '-';
        return numeric ? in_range(whole_number(text), type) : read_names(text, type);
    }
    default:
        return std::nullopt;
    }
}

void write_string_enum(form_writer& out, std::int64_t value, const enum_type& type) {
    const auto found = std::ranges::find(type.names, value, &enum_name::value);
    if (found == type.names.end())
        out.integer(value);
    else
        out.text(found->name);
}

} // namespace khaoz::worlddata::map
