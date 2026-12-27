#include "json_value.hpp"

namespace khaoz::worlddata::map {

std::optional<std::string> raw_text::decoded() const {
    // Escaped text waits for the shared json::unescaped and reads as unreadable until then.
    if (fault != json::text_fault::none || escaped)
        return std::nullopt;
    return std::string(raw);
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

std::optional<bool> json_value::boolean() const {
    auto reader = before_;
    const auto* earlier = reader.text().data();
    reader.read();
    // The shared reader leaves the text of an earlier token in place for a literal.
    const auto word = reader.text();
    if (word.data() == earlier || (word != "true" && word != "false"))
        return std::nullopt;
    return word == "true";
}

void json_value::skip(json::token_reader& reader) {
    const auto depth = reader.depth();
    reader.read();
    while (reader.depth() > depth)
        reader.read();
}

} // namespace khaoz::worlddata::map
