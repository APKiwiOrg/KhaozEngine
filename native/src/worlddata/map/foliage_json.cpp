#include "foliage_json.hpp"

#include "map_json.hpp"
#include "typed_value.hpp"

#include "../json/js_escape.hpp"
#include "../json/json_reader.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>

namespace khaoz::worlddata::map::foliage {

location location::property(std::string_view name) const {
    auto result = *this;
    if (track_members)
        result.path = member_path(path, name);
    return result;
}

location location::item(std::string_view name, std::size_t position) const {
    auto result = property(name);
    result.path = item_path(result.path, position);
    result.index = static_cast<std::int32_t>(position);
    return result;
}

refusal location::error(reason code) const noexcept {
    refusal result(code);
    if (track_members)
        result.field_path(std::string_view(path));
    if (index)
        result.index(*index);
    if (layer_id)
        result.layer_id(*layer_id);
    if (key)
        result.foliage_chunk_x(key->x).foliage_chunk_z(key->z);
    return result;
}

void location::reject(reason code) const { khaoz::worlddata::map::reject(error(code)); }

std::string_view text_view(const raw_text& raw, std::string& decoded) {
    if (raw.fault != json::text_fault::none)
        refuse_unreadable();
    if (!raw.escaped)
        return raw.raw;
    decoded = json::unescaped(raw.raw);
    return decoded;
}

void require_object(const json_value& value, const location& at) {
    if (value.kind() != json_kind::object)
        at.reject(reason::schema_object_required);
}

std::size_t count_array(const json_value& value, std::string_view name, std::size_t max, const location& at) {
    if (value.kind() != json_kind::array)
        at.property(name).reject(reason::schema_array_required);
    std::size_t count = 0;
    value.for_each_element([&](std::size_t, const json_value&) { ++count; });
    if (count > max)
        khaoz::worlddata::map::reject(at.property(name)
                                          .error(reason::work_capacity_exceeded)
                                          .budget(name)
                                          .actual_count(static_cast<std::int64_t>(count))
                                          .limit(static_cast<std::int64_t>(max)));
    return count;
}

digest256 parse_digest(std::string_view text) {
    const auto digit = [](char value) {
        if (value >= '0' && value <= '9')
            return value - '0';
        if (value >= 'a' && value <= 'f')
            return value - 'a' + 10;
        return -1;
    };
    const auto reject = [&] { khaoz::worlddata::map::reject(refusal(reason::digest_malformed).actual_hash(text)); };
    digest256 result{};
    if (text.size() != result.size() * 2)
        reject();
    for (std::size_t index = 0; index < result.size(); ++index) {
        const int high = digit(text[index * 2]);
        const int low = digit(text[index * 2 + 1]);
        if (high < 0 || low < 0)
            reject();
        result[index] = static_cast<std::byte>(high * 16 + low);
    }
    return result;
}

std::string_view values::text(const json_value& value, const location& at) const {
    if (value.kind() != json_kind::string)
        at.reject(reason::schema_value_required);
    std::string decoded;
    return result_.intern(text_view(value.string(), decoded));
}

std::optional<double> values::number(const json_value& value) const {
    if (value.kind() != json_kind::number)
        return std::nullopt;
    double result = 0;
    if (json::parse_number(fp_, value.number(), result) == json::number_status::parsed && std::isfinite(result))
        return result;
    return std::nullopt;
}

float values::finite(const json_value& value, const location& at) const {
    if (value.kind() == json_kind::number) {
        float result = 0;
        if (json::parse_number(fp_, value.number(), result) == json::number_status::parsed && std::isfinite(result))
            return result;
    }
    auto detail = at.error(reason::value_nonfinite);
    if (const auto actual = number(value))
        detail.actual_number(*actual);
    khaoz::worlddata::map::reject(detail);
}

std::int64_t values::integer_in(const json_value& value, const location& at, std::int64_t minimum,
                                std::int64_t maximum) const {
    const bool numeric = value.kind() == json_kind::number;
    const auto actual = numeric ? whole_of(value) : std::nullopt;
    if (actual && *actual >= minimum && *actual <= maximum && (minimum < 0 || !value.number().starts_with('-')))
        return *actual;
    auto detail = at.error(reason::value_outside_range).minimum_integer(minimum).maximum_integer(maximum);
    if (actual)
        detail.actual_integer(*actual);
    if (const auto real = number(value))
        detail.actual_number(*real);
    khaoz::worlddata::map::reject(detail);
}

std::int32_t values::integer(const json_value& value, const location& at) const {
    return static_cast<std::int32_t>(
        integer_in(value, at, std::numeric_limits<std::int32_t>::min(), std::numeric_limits<std::int32_t>::max()));
}

std::uint16_t values::material_id(const json_value& value, const location& at) const {
    return static_cast<std::uint16_t>(integer_in(value, at, 0, std::numeric_limits<std::uint16_t>::max()));
}

bool values::boolean(const json_value& value, const location& at) {
    if (value.kind() != json_kind::boolean)
        at.reject(reason::schema_boolean_required);
    return value.boolean();
}

void values::version(const json_value& value, const location& at) const {
    const auto actual = integer(value, at);
    if (actual != 1)
        khaoz::worlddata::map::reject(
            at.error(reason::schema_payload_version_unsupported).actual_version(actual).supported_versions({1}));
}

} // namespace khaoz::worlddata::map::foliage
