#include "map_random_rows.hpp"

#include "common/fp_scope.hpp"

#include <stdexcept>

namespace map_random {

using khaoz::worlddata::map::form_writer;
using khaoz::worlddata::map::json_value;
using khaoz::worlddata::map::member_order;

namespace {

std::string decoded(khaoz::worlddata::map::raw_text raw) {
    auto value = raw.decoded();
    if (!value)
        throw std::logic_error("Invalid text in the fixture");
    return std::move(*value);
}

} // namespace

row row::read(std::string_view bytes) { return read(json_value::document(bytes)); }

row row::read(const json_value& value) {
    row result(value.kind());
    switch (result.kind_) {
    case json_kind::object:
        value.for_each_member([&](const auto& name, const auto& child) {
            result.names_.push_back(decoded(name));
            result.children_.push_back(read(child));
        });
        break;
    case json_kind::array:
        value.for_each_element([&](std::size_t, const auto& child) { result.children_.push_back(read(child)); });
        break;
    case json_kind::string:
        result.scalar_ = decoded(value.string());
        break;
    case json_kind::number:
        result.scalar_ = value.number();
        break;
    case json_kind::boolean:
        result.scalar_ = value.boolean() ? "true" : "false";
        break;
    case json_kind::null:
        result.scalar_ = "null";
        break;
    }
    return result;
}

row row::text(std::string_view value) {
    row result(json_kind::string);
    result.scalar_ = value;
    return result;
}

row row::integer(std::int64_t value) {
    row result(json_kind::number);
    result.scalar_ = std::to_string(value);
    return result;
}

row row::number(double value) {
    const khaoz::fp::FpScope scope;
    row result(json_kind::number);
    form_writer out(scope, result.scalar_, member_order::written);
    out.number(value);
    return result;
}

row row::flag(bool value) {
    row result(json_kind::boolean);
    result.scalar_ = value ? "true" : "false";
    return result;
}

const row* row::find(std::string_view name) const {
    const auto at = std::ranges::find(names_, name);
    return at == names_.end() ? nullptr : &children_[static_cast<std::size_t>(at - names_.begin())];
}

std::size_t row::required_member(std::string_view name) const {
    const auto at = std::ranges::find(names_, name);
    if (at == names_.end())
        throw std::logic_error("Missing fixture field " + std::string(name));
    return static_cast<std::size_t>(at - names_.begin());
}

const row& row::get(std::string_view name) const { return children_[required_member(name)]; }

row& row::get(std::string_view name) { return children_[required_member(name)]; }

void row::require_array() const {
    if (kind_ != json_kind::array)
        throw std::logic_error("Fixture field was not an array");
}

const row::list& row::elements() const {
    require_array();
    return children_;
}

row::list& row::elements() {
    require_array();
    return children_;
}

std::string row::text() const {
    if (kind_ != json_kind::string)
        throw std::logic_error("Fixture field was not a string");
    return scalar_;
}

void row::set(std::string_view name, row value) {
    const auto at = std::ranges::find(names_, name);
    if (at == names_.end()) {
        names_.emplace_back(name);
        children_.push_back(std::move(value));
    } else {
        children_[static_cast<std::size_t>(at - names_.begin())] = std::move(value);
    }
}

std::string row::json() const {
    const khaoz::fp::FpScope scope;
    std::string bytes;
    form_writer out(scope, bytes, member_order::written);
    write(out);
    return bytes;
}

void row::write(form_writer& out) const {
    switch (kind_) {
    case json_kind::object: {
        std::vector<form_writer::member> fields;
        fields.reserve(names_.size());
        for (std::size_t index = 0; index < names_.size(); ++index)
            fields.push_back({names_[index], [&, index] { children_[index].write(out); }});
        out.object(std::move(fields));
        break;
    }
    case json_kind::array:
        out.array([&] {
            for (const auto& child : children_)
                child.write(out);
        });
        break;
    case json_kind::string:
        out.text(scalar_);
        break;
    case json_kind::number:
        out.number_text(scalar_);
        break;
    case json_kind::boolean:
        out.boolean(enabled());
        break;
    case json_kind::null:
        out.null();
        break;
    }
}

} // namespace map_random
