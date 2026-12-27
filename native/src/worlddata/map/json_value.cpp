#include "json_value.hpp"

#include "../json/js_escape.hpp"

namespace khaoz::worlddata::map {

std::optional<std::string> raw_text::decoded() const {
    if (fault != json::text_fault::none)
        return std::nullopt;
    return escaped ? json::unescaped(raw) : std::string(raw);
}

json_kind json_value::kind() const {
    auto reader = before_;
    switch (reader.read()) {
    case json::token::start_object:
        return json_kind::object;
    case json::token::start_array:
        return json_kind::array;
    case json::token::string:
        return json_kind::string;
    case json::token::number:
        return json_kind::number;
    case json::token::boolean:
        return json_kind::boolean;
    case json::token::null:
        return json_kind::null;
    default:
        throw json::read_error{};
    }
}

raw_text json_value::string() const {
    auto reader = before_;
    reader.read();
    return {reader.text(), reader.escaped(), reader.fault()};
}

std::string_view json_value::number() const {
    auto reader = before_;
    reader.read();
    return reader.text();
}

bool json_value::boolean() const {
    auto reader = before_;
    reader.read();
    return reader.text() == "true";
}

bool json_value::has_readable_text() const {
    auto reader = before_;
    const auto depth = reader.depth();
    do {
        reader.read();
        if (reader.fault() != json::text_fault::none)
            return false;
    } while (reader.depth() > depth);
    return true;
}

void json_value::skip(json::token_reader& reader) {
    const auto depth = reader.depth();
    reader.read();
    while (reader.depth() > depth)
        reader.read();
}

} // namespace khaoz::worlddata::map
