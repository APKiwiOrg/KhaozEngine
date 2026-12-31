#include "canonical_text.hpp"

#include "../json/js_escape.hpp"
#include "../json/token_reader.hpp"

#include <algorithm>
#include <charconv>
#include <cstdint>
#include <system_error>

namespace khaoz::worlddata::map {
namespace {

/// The place behind the closing quote of the text that starts here.
std::size_t text_end(std::string_view text, std::size_t start) {
    for (auto at = start + 1; (at = text.find_first_of("\"\\", at)) != std::string_view::npos; at += 2)
        if (text[at] == '"')
            return at + 1;
    throw json::read_error{};
}

/// The place behind the value that starts here.
std::size_t value_end(std::string_view text, std::size_t start) {
    std::size_t depth = 0;
    for (auto at = start; at < text.size();) {
        switch (text[at]) {
        case '"':
            at = text_end(text, at);
            break;
        case '{':
        case '[':
            ++depth;
            ++at;
            continue;
        case '}':
        case ']':
            if (depth == 0)
                return at;
            --depth;
            ++at;
            break;
        case ',':
            if (depth == 0)
                return at;
            ++at;
            continue;
        default:
            ++at;
            continue;
        }
        if (depth == 0)
            return at;
    }
    throw json::read_error{};
}

/// The member whose name starts here.
canonical_member member_at(std::string_view text, std::size_t at) {
    if (at >= text.size() || text[at] != '"')
        throw json::read_error{};
    const auto colon = text_end(text, at);
    if (colon + 1 >= text.size() || text[colon] != ':')
        throw json::read_error{};
    const auto end = value_end(text, colon + 1);
    return {text.substr(at + 1, colon - at - 2), text.substr(colon + 1, end - colon - 1)};
}

std::size_t member_size(const canonical_member& member) noexcept {
    return member.name.size() + 3 + member.value.size();
}

/// Calls visit(at) for the start of each entry, which gives the place behind it.
template <typename Visit> void for_each_entry(std::string_view text, char open, char close, Visit visit) {
    if (text.size() < 2 || text.front() != open || text.back() != close)
        throw json::read_error{};
    for (std::size_t at = 1; at + 1 < text.size(); ++at) {
        at = visit(at);
        if (at >= text.size() || (text[at] != ',' && at + 1 != text.size()))
            throw json::read_error{};
    }
}

/// Takes the next UTF-16 unit out of a canonical text without its quotes.
std::uint32_t next_unit(std::string_view& text) {
    const char first = text.front();
    if (first != '\\') {
        text.remove_prefix(1);
        return static_cast<unsigned char>(first);
    }
    if (text.size() < 2)
        throw json::read_error{};
    if (text[1] != 'u') {
        constexpr std::string_view names("bfnrt\\");
        const auto found = names.find(text[1]);
        if (found == std::string_view::npos)
            throw json::read_error{};
        text.remove_prefix(2);
        return static_cast<unsigned char>("\b\f\n\r\t\\"[found]);
    }
    std::uint32_t unit = 0;
    const auto digits = text.substr(2, 4);
    const auto read = std::from_chars(digits.data(), digits.data() + digits.size(), unit, 16);
    if (read.ec != std::errc{} || read.ptr != digits.data() + 4)
        throw json::read_error{};
    text.remove_prefix(6);
    return unit;
}

} // namespace

canonical_object::canonical_object(std::string_view text) {
    for_each_entry(text, '{', '}', [&](std::size_t at) {
        if (members_.size() == canonical_member_limit)
            throw json::read_error{};
        members_.push_back(member_at(text, at));
        return at + member_size(members_.back());
    });
}

canonical_walk::canonical_walk(std::string_view text) {
    if (text.size() < 2 || text.front() != '{' || text.back() != '}')
        throw json::read_error{};
    // The closing bracket stays, so the last value has an end like every other.
    rest_ = text.substr(1);
    if (rest_.size() > 1)
        step();
}

void canonical_walk::step() {
    next_ = member_at(rest_, 0);
    rest_.remove_prefix(member_size(*next_));
}

std::optional<std::string_view> canonical_walk::maybe(std::string_view name) {
    if (!next_ || next_->name != name)
        return std::nullopt;
    const auto value = next_->value;
    next_.reset();
    if (rest_.starts_with(',')) {
        rest_.remove_prefix(1);
        step();
    } else if (rest_ != "}") {
        throw json::read_error{};
    }
    return value;
}

std::optional<std::string_view> canonical_object::find(std::string_view name) const noexcept {
    const auto found = std::ranges::find(members_, name, &canonical_member::name);
    return found == members_.end() ? std::nullopt : std::optional(found->value);
}

std::string_view canonical_object::at(std::string_view name) const {
    if (const auto found = find(name))
        return *found;
    throw json::read_error{};
}

void canonical_elements::iterator::find_end() {
    if (list_.size() < 2 || list_.front() != '[' || list_.back() != ']')
        throw json::read_error{};
    if (at_ + 1 >= list_.size())
        return;
    end_ = value_end(list_, at_);
    if (end_ >= list_.size() || (list_[end_] != ',' && end_ + 1 != list_.size()))
        throw json::read_error{};
}

std::vector<std::string_view> canonical_items(std::string_view text, std::size_t room) {
    std::vector<std::string_view> items;
    items.reserve(room);
    for_each_entry(text, '[', ']', [&](std::size_t at) {
        const auto end = value_end(text, at);
        items.push_back(text.substr(at, end - at));
        return end;
    });
    return items;
}

std::size_t canonical_cells(std::string_view text, std::span<std::string_view> cells) {
    std::size_t count = 0;
    for_each_entry(text, '[', ']', [&](std::size_t at) {
        const auto end = value_end(text, at);
        if (count < cells.size())
            cells[count] = text.substr(at, end - at);
        ++count;
        return end;
    });
    return count;
}

std::string_view canonical_inside(std::string_view quoted) {
    if (quoted.size() < 2 || quoted.front() != '"' || quoted.back() != '"')
        throw json::read_error{};
    return quoted.substr(1, quoted.size() - 2);
}

std::string canonical_decoded(std::string_view quoted) { return json::unescaped(canonical_inside(quoted)); }

std::u16string canonical_units(std::string_view quoted) {
    auto rest = canonical_inside(quoted);
    std::u16string units;
    units.reserve(rest.size());
    while (!rest.empty())
        units.push_back(static_cast<char16_t>(next_unit(rest)));
    return units;
}

int canonical_order(std::string_view a, std::string_view b) {
    a = canonical_inside(a);
    b = canonical_inside(b);
    while (!a.empty() && !b.empty())
        if (const auto x = next_unit(a), y = next_unit(b); x != y)
            return x < y ? -1 : 1;
    return a.empty() ? (b.empty() ? 0 : -1) : 1;
}

std::string canonical_line(std::string_view indented) {
    std::string line;
    line.reserve(indented.size());
    for (std::size_t at = 0; at < indented.size();) {
        if (indented[at] == '"') {
            const auto end = text_end(indented, at);
            line.append(indented.substr(at, end - at));
            at = end;
            continue;
        }
        if (indented[at] != ' ' && indented[at] != '\n')
            line.push_back(indented[at]);
        ++at;
    }
    return line;
}

} // namespace khaoz::worlddata::map
