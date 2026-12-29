#pragma once

#include "json_value.hpp"
#include "map_json.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map::water_wire {

inline bool is_kind(const json_value& value, json_kind kind) { return value.kind() == kind; }

inline bool is_kind(json::node value, json_kind kind) {
    switch (kind) {
    case json_kind::object:
        return value.kind() == json::value_kind::object;
    case json_kind::array:
        return value.kind() == json::value_kind::array;
    case json_kind::string:
        return value.kind() == json::value_kind::string;
    case json_kind::number:
        return value.kind() == json::value_kind::number;
    default:
        return false;
    }
}

template <typename Value>
void require_kind(const Value& value, json_kind kind, refusal_reason reason, std::string_view path) {
    if (!is_kind(value, kind))
        reject(refusal(reason).field_path(path));
}

inline std::string readable(raw_text text) {
    if (auto decoded = text.decoded())
        return std::move(*decoded);
    throw json::invalid_text{};
}

template <typename Value, std::size_t N> class fields {
  public:
    fields(const Value& value, const std::array<std::string_view, N>& names, std::string_view path,
           std::size_t required = N) {
        require_kind(value, json_kind::object, refusal_reason::schema_object_required, path);
        value.for_each_member([&](const auto& raw, const Value& child) {
            const auto name = [&] {
                if constexpr (std::is_same_v<Value, json_value>)
                    return readable(raw);
                else
                    return raw;
            }();
            const auto at = std::ranges::find(names, name);
            if (at == names.end())
                reject(refusal(refusal_reason::schema_member_unknown)
                           .field_path(std::string_view(member_path(path, name))));
            auto& item = values_[static_cast<std::size_t>(at - names.begin())];
            if (item)
                reject(refusal(refusal_reason::schema_member_duplicate)
                           .field_path(std::string_view(member_path(path, name))));
            item = child;
        });
        for (std::size_t index = 0; index < required; ++index)
            if (!values_[index])
                reject(refusal(refusal_reason::schema_member_missing)
                           .field_path(std::string_view(member_path(path, names[index]))));
    }

    [[nodiscard]] const Value& operator[](std::size_t index) const {
        const auto& value = values_[index];
        if (!value)
            throw std::logic_error("missing checked water member");
        return *value;
    }
    [[nodiscard]] bool has(std::size_t index) const { return values_[index].has_value(); }

  private:
    std::array<std::optional<Value>, N> values_;
};

inline std::string decoded_text(const json_value& value) { return readable(value.string()); }
inline std::string_view decoded_text(json::node value) { return value.string(); }

template <typename Value> auto text(const Value& value, std::string_view path) {
    require_kind(value, json_kind::string, refusal_reason::schema_value_required, path);
    return decoded_text(value);
}

template <typename Value> std::int64_t decimal(const Value& value, std::string_view path) {
    const auto decoded = text(value, path);
    if (const auto result = canonical_int64(decoded))
        return *result;
    reject(refusal(refusal_reason::schema_int64_malformed)
               .field_path(path)
               .actual_text(std::string_view(decoded))
               .minimum_integer(std::numeric_limits<std::int64_t>::min())
               .maximum_integer(std::numeric_limits<std::int64_t>::max()));
}

inline std::string_view number_text(const json_value& value) { return value.number(); }
inline std::string_view number_text(json::node value) { return value.number_text(); }

template <typename Value> std::int32_t integer(const Value& value) {
    std::int32_t result{};
    if (!is_kind(value, json_kind::number) || !parse_integer(number_text(value), result))
        throw json::invalid_text{};
    return result;
}

template <typename Value, std::size_t N>
std::size_t named(const Value& value, std::string_view path, const std::array<std::string_view, N>& names,
                  std::string_view enum_type) {
    const auto decoded = text(value, path);
    const auto at = std::ranges::find(names, decoded);
    if (at == names.end())
        reject(refusal(refusal_reason::schema_enum_unsupported)
                   .field_path(path)
                   .actual_text(std::string_view(decoded))
                   .enum_type(enum_type));
    return static_cast<std::size_t>(at - names.begin());
}

inline std::size_t array_size(json::node value) { return value.size(); }
inline std::size_t array_size(const json_value& value) {
    std::size_t count = 0;
    value.for_each_element([&](std::size_t, const json_value&) { ++count; });
    return count;
}

template <typename Storage, typename Value, typename Read>
auto rows(Storage& storage, const Value& value, std::string_view path, Read read) {
    require_kind(value, json_kind::array, refusal_reason::schema_array_required, path);
    using row = decltype(read(value, path));
    const auto count = array_size(value);
    auto* data = storage.template allocate<row>(count);
    value.for_each_element([&](std::size_t index, const Value& child) {
        std::construct_at(data + index, read(child, item_path(path, index)));
    });
    return std::span<const row>(data, count);
}

} // namespace khaoz::worlddata::map::water_wire
