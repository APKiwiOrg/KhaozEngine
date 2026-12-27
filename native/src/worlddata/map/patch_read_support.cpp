#include "patch_read.hpp"

#include "int128.hpp"

namespace khaoz::worlddata::map::patch_wire {

node property(node value, std::string_view name) {
    const auto found = member(value, name);
    if (found.kind() == value_kind::missing)
        throw malformed{};
    return found;
}

void members(node value, std::initializer_list<std::string_view> names, std::string_view path) {
    using enum refusal_reason;
    const auto refuse = [&](refusal_reason reason, std::string_view name) {
        auto error = refusal(reason);
        if (!path.empty()) {
            if (reason == schema_object_required)
                error.field_path(path);
            else {
                const auto field = member_path(path, name);
                error.field_path(std::string_view(field));
            }
        } else if (reason != schema_object_required) {
            error.field_path(name);
        }
        reject(error);
    };
    if (value.kind() != value_kind::object)
        refuse(schema_object_required, {});
    std::uint64_t seen = 0;
    value.for_each_member([&](std::string_view name, node) {
        const auto found = std::find(names.begin(), names.end(), name);
        if (found == names.end())
            refuse(schema_member_unknown, name);
        const auto bit = std::uint64_t{1} << static_cast<std::size_t>(found - names.begin());
        if ((seen & bit) != 0)
            refuse(schema_member_duplicate, name);
        seen |= bit;
    });
    std::size_t index = 0;
    for (const auto name : names) {
        if ((seen & (std::uint64_t{1} << index)) == 0)
            refuse(schema_member_missing, name);
        ++index;
    }
}

std::size_t array_count(node array, std::size_t max_count, std::string_view name) {
    if (array.kind() != value_kind::array)
        reject(refusal(refusal_reason::schema_array_required).field_path(name));
    const auto count = array.size();
    if (count > max_count)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .field_path(name)
                   .budget(name)
                   .actual_count(static_cast<std::int64_t>(count))
                   .limit(static_cast<std::int64_t>(max_count)));
    return count;
}

std::size_t water_array_count(node array, std::string_view path) {
    if (array.kind() != value_kind::array)
        reject(refusal(refusal_reason::schema_array_required).field_path(path));
    return array.size();
}

std::optional<std::string_view> nullable_string(node value) {
    if (value.kind() == value_kind::null)
        return std::nullopt;
    if (value.kind() != value_kind::string)
        throw malformed{};
    return value.string();
}

std::string_view required_text(node value, std::string_view field) {
    const auto text = nullable_string(value);
    if (!text || blank(*text)) {
        auto error = refusal(refusal_reason::schema_value_required).field_path(field);
        if (text)
            error.actual_text(*text);
        reject(error);
    }
    if (const auto length = utf16_length(*text); length > max_patch_encoded_bytes)
        reject(patch_payload_limit().field_path(field).actual_count(static_cast<std::int64_t>(length)));
    return *text;
}

std::int64_t signed_decimal(node value, std::string_view field, bool water) {
    if (water && value.kind() != value_kind::string)
        reject(refusal(refusal_reason::schema_value_required).field_path(field));
    const auto text = nullable_string(value);
    if (text) {
        if (const auto result = canonical_int64(*text))
            return *result;
    }
    auto error = refusal(refusal_reason::schema_int64_malformed)
                     .field_path(field)
                     .minimum_integer(std::numeric_limits<std::int64_t>::min())
                     .maximum_integer(std::numeric_limits<std::int64_t>::max());
    if (text)
        error.actual_text(*text);
    reject(error);
}

patch_key_view read_key(node value) {
    members(value, {"surfaceId", "slotX", "slotZ"});
    return {required_text(property(value, "surfaceId"), "surfaceId"), signed_decimal(property(value, "slotX"), "slotX"),
            signed_decimal(property(value, "slotZ"), "slotZ")};
}

lattice_address read_address(node value, std::string_view path) {
    const auto water = !path.empty();
    members(value, {"x", "z", "d"}, path);
    const auto x = signed_decimal(property(value, "x"), water ? member_path(path, "x") : std::string("x"), water);
    const auto z = signed_decimal(property(value, "z"), water ? member_path(path, "z") : std::string("z"), water);
    auto denominator = number<std::int32_t>(property(value, "d"));
    if (denominator < 1)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path("denominator")
                   .actual_integer(denominator)
                   .minimum_integer(1));
    const auto magnitude_gcd = gcd(uint128::from(magnitude(x)), uint128::from(magnitude(z)));
    const auto factor =
        static_cast<std::int32_t>(gcd(magnitude_gcd, uint128::from(static_cast<std::uint64_t>(denominator))).low);
    denominator /= factor;
    if (denominator > 64)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path("denominator")
                   .actual_integer(denominator)
                   .minimum_integer(1)
                   .maximum_integer(64));
    return {x / factor, z / factor, denominator};
}

patch_key_view retain_key(patch_storage& storage, patch_key_view key) {
    key.surface_id = storage.intern(key.surface_id);
    return key;
}

} // namespace khaoz::worlddata::map::patch_wire
