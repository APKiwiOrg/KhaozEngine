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

json_value json_value::read() const {
    auto value = *this;
    if (first_ == json::token::none) {
        auto reader = before_;
        const auto first = reader.read();
        value.keep(first, reader);
    }
    return value;
}

json_kind json_value::kind() const {
    switch (first_ != json::token::none ? first_ : read().first_) {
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

raw_text json_value::string() const { return first_ != json::token::none ? scalar_ : read().scalar_; }

std::string_view json_value::number() const { return string().raw; }

bool json_value::boolean() const { return string().raw == "true"; }

bool json_value::has_readable_text() const {
    if (spans_ != nullptr && spans_->readable())
        return true;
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

// The bytes of the first character of a checked text, an escaped surrogate pair as one.
std::size_t character_width(std::string_view text) {
    if (text.front() == '\\') {
        if (text[1] != 'u')
            return 2;
        const bool high_surrogate =
            (text[2] == 'D' || text[2] == 'd') && std::string_view("89abAB").find(text[3]) != std::string_view::npos;
        return high_surrogate ? 12 : 6;
    }
    const auto lead = static_cast<unsigned char>(text.front());
    return lead < 0x80U ? 1 : lead < 0xE0U ? 2 : lead < 0xF0U ? 3 : 4;
}

} // namespace

std::size_t compact_text_size(const raw_text& text, std::string& scratch) {
    if (text.fault != json::text_fault::none)
        reject(refusal(refusal_reason::schema_malformed));
    if (!text.escaped)
        return 2 + escaped_text_size(text.raw, scratch);
    // Decoded in slices, so that one huge text does not take its size in memory again.
    constexpr std::size_t slice_size = 1024;
    std::size_t size = 2;
    for (auto rest = text.raw; !rest.empty();) {
        std::size_t width = 0;
        while (width < std::min(rest.size(), slice_size))
            width += character_width(rest.substr(width));
        size += escaped_text_size(json::unescaped(rest.substr(0, width)), scratch);
        rest.remove_prefix(width);
    }
    return size;
}

std::int64_t json_value::compact_size() const {
    auto reader = before_;
    const auto start = reader.depth();
    std::bitset<json::default_json_depth + 1> arrays;
    std::bitset<json::default_json_depth + 1> needs_comma;
    std::string scratch;
    std::int64_t size = 0;
    if (omit_first_member_) {
        json_spans::cursor ends(spans_);
        (void)reader.read();
        skip_first_member(reader, ends);
        ++size;
    }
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
            size += static_cast<std::int64_t>(
                        compact_text_size({reader.text(), reader.escaped(), reader.fault()}, scratch)) +
                    (token == json::token::name ? 1 : 0);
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

json::token json_value::skip(json::token_reader& reader, json_spans::cursor& ends) {
    const auto depth = reader.depth();
    const auto first = reader.read();
    for (auto token = first;; token = reader.read()) {
        if (token == json::token::start_object || token == json::token::start_array)
            if (const auto end = ends.end_of(reader.position() - 1); end != 0)
                reader.leave(end);
        if (reader.depth() <= depth)
            return first;
    }
}

void json_value::skip_first_member(json::token_reader& reader, json_spans::cursor& ends) {
    if (reader.read() != json::token::name)
        throw json::read_error{};
    (void)skip(reader, ends);
}

json_children::json_children(const json_value& value)
    : reader_(value.before_), spans_(value.spans_), ends_(value.spans_),
      object_(reader_.read() == json::token::start_object) {
    if (value.omit_first_member_)
        json_value::skip_first_member(reader_, ends_);
}

std::optional<json_children::entry> json_children::next() {
    if (finished_)
        return std::nullopt;
    std::optional<raw_text> name;
    if (object_) {
        finished_ = reader_.read() == json::token::end_object;
        if (finished_)
            return std::nullopt;
        name = raw_text{reader_.text(), reader_.escaped(), reader_.fault()};
    }
    json_value value(reader_, spans_);
    const auto first = json_value::skip(reader_, ends_);
    finished_ = first == json::token::end_array;
    if (finished_)
        return std::nullopt;
    value.keep(first, reader_);
    return entry{name, value};
}

} // namespace khaoz::worlddata::map
