#include "json_value.hpp"

#include "refusal_error.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>
#include <bitset>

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

std::size_t escaped_text_size(std::string_view text, std::string& scratch) {
    std::size_t size = 0;
    while (!text.empty()) {
        constexpr std::size_t chunk_size = 1024;
        auto count = std::min(text.size(), chunk_size);
        while (count < text.size() && (static_cast<unsigned char>(text[count]) & 0xc0U) == 0x80U)
            ++count;
        scratch.clear();
        json::append_escaped(scratch, text.substr(0, count));
        size += scratch.size();
        text.remove_prefix(count);
    }
    return size;
}

namespace {

std::int64_t quoted_size(const json::token_reader& reader, std::string& scratch) {
    if (reader.fault() != json::text_fault::none)
        reject(refusal(refusal_reason::schema_malformed));
    const auto decoded = reader.escaped() ? json::unescaped(reader.text()) : std::string{};
    const auto text = reader.escaped() ? std::string_view(decoded) : reader.text();
    return 2 + static_cast<std::int64_t>(escaped_text_size(text, scratch));
}

} // namespace

std::int64_t json_value::compact_size() const {
    auto reader = before_;
    const auto start = reader.depth();
    std::bitset<json::default_json_depth + 1> arrays;
    std::bitset<json::default_json_depth + 1> needs_comma;
    std::string scratch;
    std::int64_t size = 0;
    do {
        const auto parent = reader.depth();
        const auto token = reader.read();
        if (token == json::token::end_object || token == json::token::end_array) {
            ++size;
            continue;
        }
        if (token == json::token::name || arrays[parent]) {
            size += needs_comma[parent] ? 1 : 0;
            needs_comma.set(parent);
        }
        switch (token) {
        case json::token::start_object:
        case json::token::start_array:
            ++size;
            arrays.set(reader.depth(), token == json::token::start_array);
            needs_comma.reset(reader.depth());
            break;
        case json::token::name:
        case json::token::string:
            size += quoted_size(reader, scratch) + (token == json::token::name ? 1 : 0);
            break;
        case json::token::boolean:
        case json::token::number:
        case json::token::null:
            size += static_cast<std::int64_t>(reader.text().size());
            break;
        default:
            throw json::read_error{};
        }
    } while (reader.depth() > start);
    return size;
}

void json_value::skip(json::token_reader& reader) {
    const auto depth = reader.depth();
    reader.read();
    while (reader.depth() > depth)
        reader.read();
}

json_children::json_children(const json_value& value)
    : reader_(value.before_), object_(reader_.read() == json::token::start_object) {}

std::optional<json_children::entry> json_children::next() {
    if (finished_)
        return std::nullopt;
    std::optional<raw_text> name;
    if (object_) {
        finished_ = reader_.read() == json::token::end_object;
        if (!finished_)
            name = raw_text{reader_.text(), reader_.escaped(), reader_.fault()};
    } else {
        auto ahead = reader_;
        finished_ = ahead.read() == json::token::end_array;
    }
    if (finished_)
        return std::nullopt;
    const json_value value(reader_);
    json_value::skip(reader_);
    return entry{name, value};
}

} // namespace khaoz::worlddata::map
