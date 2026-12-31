#include "normal_form.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"

#include "../json/dotnet_number_text.hpp"
#include "../json/js_escape.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::string readable(const raw_text& text) {
    auto decoded = text.decoded();
    if (!decoded)
        reject(refusal(refusal_reason::schema_malformed));
    return *std::move(decoded);
}

std::string_view first_letters(std::string_view utf8) noexcept {
    constexpr std::size_t most = 4096;
    if (utf8.size() <= most)
        return utf8;
    auto end = most;
    while (end > 0 && (static_cast<unsigned char>(utf8[end]) & 0xC0U) == 0x80U)
        --end;
    return utf8.substr(0, end == 0 ? utf8.size() : end);
}

} // namespace

void form_writer::flush() {
    if (hash_ != nullptr)
        hash_->append(std::as_bytes(std::span(output_)));
    else if (byte_count_ != nullptr)
        *byte_count_ += output_.size();
    else
        return;
    output_.clear();
}

void form_writer::begin_value() {
    if ((hash_ != nullptr || byte_count_ != nullptr) && output_.size() >= flush_at)
        flush();
    if (places_.empty() || places_.back() == place::member)
        return;
    if (places_.back() == place::later_element)
        output_.push_back(',');
    places_.back() = place::later_element;
}

void form_writer::quoted(std::string_view utf8) {
    if (byte_count_ != nullptr) {
        flush();
        *byte_count_ += 2 + escaped_text_size(utf8, output_);
        output_.clear();
        return;
    }
    output_.push_back('"');
    // A hash takes a long text in pieces that end between two letters, so that it never stands in memory as a whole.
    for (auto rest = utf8; !rest.empty();) {
        const auto piece = hash_ == nullptr ? rest : first_letters(rest);
        json::append_escaped(output_, piece);
        rest.remove_prefix(piece.size());
        if (hash_ != nullptr && output_.size() >= flush_at)
            flush();
    }
    output_.push_back('"');
}

void form_writer::object(std::vector<member> members) {
    begin_value();
    if (order_ == member_order::ordinal)
        std::ranges::sort(members, ordinal_less{}, &member::name);
    output_.push_back('{');
    bool first = true;
    for (const auto& entry : members) {
        if (!std::exchange(first, false))
            output_.push_back(',');
        quoted(entry.name);
        output_.push_back(':');
        places_.push_back(place::member);
        entry.value();
        places_.pop_back();
    }
    output_.push_back('}');
}

void form_writer::array(const std::function<void()>& elements) {
    begin_value();
    output_.push_back('[');
    places_.push_back(place::first_element);
    elements();
    places_.pop_back();
    output_.push_back(']');
}

void form_writer::text(std::string_view utf8) {
    begin_value();
    quoted(utf8);
}

void form_writer::integer(std::int64_t value) {
    std::array<char, 21> buffer{};
    const auto end = std::to_chars(buffer.data(), buffer.data() + buffer.size(), value).ptr;
    literal({buffer.data(), end});
}

void form_writer::number(float value) {
    if (!std::isfinite(value))
        return mark_unwritable();
    begin_value();
    json::append_number(document_fp_, output_, value);
}

void form_writer::number(double value) {
    if (!std::isfinite(value))
        return mark_unwritable();
    begin_value();
    json::append_number(document_fp_, output_, value);
}

void form_writer::mark_unwritable() {
    finite_ = false;
    null();
}

void form_writer::encoded(std::string_view bytes) {
    if (order_ == member_order::written)
        literal(bytes);
    else
        copy(json_value::document(bytes));
}

// The reader bounds the depth of a checked text, so this recursion is bounded too.
void form_writer::copy(const json_value& value) {
    switch (value.kind()) {
    case json_kind::object: {
        std::vector<std::pair<std::string, json_value>> read;
        value.for_each_member(
            [&](const raw_text& name, const json_value& child) { read.emplace_back(readable(name), child); });
        std::vector<member> members;
        members.reserve(read.size());
        for (const auto& [name, child] : read)
            members.push_back({name, [this, &child] { copy(child); }});
        object(std::move(members));
        return;
    }
    case json_kind::array:
        array([&] { value.for_each_element([&](std::size_t, const json_value& child) { copy(child); }); });
        return;
    case json_kind::string:
        text(readable(value.string()));
        return;
    case json_kind::number:
        number_text(value.number());
        return;
    case json_kind::boolean:
        boolean(value.boolean());
        return;
    case json_kind::null:
        null();
        return;
    }
}

} // namespace khaoz::worlddata::map
