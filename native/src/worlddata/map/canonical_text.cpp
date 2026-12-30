#include "canonical_text.hpp"

#include "../json/js_escape.hpp"
#include "../json/token_reader.hpp"

#include <algorithm>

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

} // namespace

canonical_object::canonical_object(std::string_view text) {
    for_each_entry(text, '{', '}', [&](std::size_t at) {
        if (text[at] != '"')
            throw json::read_error{};
        const auto colon = text_end(text, at);
        if (colon + 1 >= text.size() || text[colon] != ':')
            throw json::read_error{};
        const auto end = value_end(text, colon + 1);
        members_.push_back({text.substr(at + 1, colon - at - 2), text.substr(colon + 1, end - colon - 1)});
        return end;
    });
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

std::vector<std::string_view> canonical_items(std::string_view text) {
    std::vector<std::string_view> items;
    for_each_entry(text, '[', ']', [&](std::size_t at) {
        const auto end = value_end(text, at);
        items.push_back(text.substr(at, end - at));
        return end;
    });
    return items;
}

std::string_view canonical_inside(std::string_view quoted) {
    if (quoted.size() < 2 || quoted.front() != '"' || quoted.back() != '"')
        throw json::read_error{};
    return quoted.substr(1, quoted.size() - 2);
}

std::string canonical_decoded(std::string_view quoted) { return json::unescaped(canonical_inside(quoted)); }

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
