#include "map_window_oracle_seats.hpp"

#include "map_window_oracle_content.hpp"
#include "map_window_oracle_raw.hpp"

#include "worlddata/map/membership_cold_input.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/space_geometry.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <optional>
#include <string>

namespace map_window_oracle {
namespace {

bool same_seat_geometry(const support_result& left, const support_result& right) {
    const auto normal = [](const std::optional<float3>& value) {
        using bits = std::array<std::uint32_t, 3>;
        return value
                   ? std::optional(bits{std::bit_cast<std::uint32_t>(value->x), std::bit_cast<std::uint32_t>(value->y),
                                        std::bit_cast<std::uint32_t>(value->z)})
                   : std::nullopt;
    };
    const bool same_legacy =
        left.legacy.has_value() == right.legacy.has_value() &&
        (!left.legacy || (left.legacy->patch == right.legacy->patch && left.legacy->slot == right.legacy->slot &&
                          left.legacy->policy == right.legacy->policy));
    return left.status() == right.status() && left.face == right.face &&
           std::bit_cast<std::uint32_t>(left.world_y) == std::bit_cast<std::uint32_t>(right.world_y) &&
           normal(left.normal) == normal(right.normal) && same_legacy;
}

} // namespace

bool same_seat(const support_result& left, const support_result& right) {
    const bool same_route =
        left.via.has_value() == right.via.has_value() && (!left.via || compare_record_ref(*left.via, *right.via) == 0);
    return same_seat_geometry(left, right) && left.space == right.space && same_route &&
           left.overlap_owners == right.overlap_owners;
}

namespace {

enum class seat_check : std::uint8_t {
    match,
    missing_placement,
    missing_binding,
    missing_support,
    no_raw_answer,
    narrow_differs,
    whole_differs
};

const effective_placement_support* support_for(const scoped_scene& scene, std::string_view id) {
    const auto& rows = scene.product().seating().supports;
    const auto at = std::ranges::find(rows, id, &effective_placement_support::id);
    return at == rows.end() ? nullptr : &*at;
}

std::optional<support_result> raw_support(const scoped_scene& whole, exact_point position,
                                          const prefab_placement_binding& binding) {
    if (exact_value::from_single(binding.reference_y.value_or(0), position.y) != exact_status::ok)
        return std::nullopt;
    const auto scope = support_seat_scope(position, whole_query());
    const authored_topology raw(whole.product().context().source(), scope);
    auto full_view = whole.product().bind_building_intent(raw.view());
    const membership_cold_view prepared(full_view);
    const bool named = binding.kind == "Surface";
    const auto midpoint = [](float low, float high) {
        return static_cast<float>((static_cast<double>(low) + high) * 0.5);
    };
    const support_request query{{scope.frame, midpoint(scope.minimum.x, scope.maximum.x), position.y.to_single(),
                                 midpoint(scope.minimum.z, scope.maximum.z)},
                                binding.surface_id,
                                binding.space_id,
                                {},
                                named ? 0 : binding.search_above.value_or(0),
                                named ? 0 : binding.search_below.value_or(0),
                                {}};
    return select_support(prepared, query, named, position).result;
}

seat_check compare_one_seat(const khaoz::fp::FpScope& fp, const scoped_scene& narrow, const scoped_scene& whole,
                            const effective_enumeration& authored, const effective_child& row, exact_point position) {
    const auto* placement = row.payload ? std::get_if<prefab_placement>(&row.payload->value) : nullptr;
    if (!placement)
        return seat_check::missing_placement;
    const auto exists = [&](const scoped_scene& scene) {
        return std::ranges::find(scene.product().seating().placements, placement->id,
                                 &effective_resolved_placement::id) != scene.product().seating().placements.end();
    };
    if (!exists(narrow) || !exists(whole))
        return seat_check::missing_placement;
    if (placement->y)
        return seat_check::match;
    if (!placement->support_binding)
        return seat_check::missing_binding;
    const auto* left = support_for(narrow, placement->id);
    const auto* right = support_for(whole, placement->id);
    if (!left || !right)
        return seat_check::missing_support;
    const bool standalone = std::ranges::find(authored.standalone_ids, placement->id) != authored.standalone_ids.end();
    const auto binding =
        standalone ? *placement->support_binding : world_support_request(fp, *placement->support_binding, row.pose);
    const auto expected = raw_support(whole, position, binding);
    if (!expected)
        return seat_check::no_raw_answer;
    // Raw membership can name a space on another floor while a named-floor seat only asks for its own floor.
    const auto agrees = binding.kind == "Surface" ? same_seat_geometry : same_seat;
    if (!agrees(*expected, left->answer.result))
        return seat_check::narrow_differs;
    if (!agrees(*expected, right->answer.result))
        return seat_check::whole_differs;
    return seat_check::match;
}

} // namespace

std::optional<std::string> compare_authored_seats(const scoped_scene& narrow, const scoped_scene& whole,
                                                  const scene_scope& scope) {
    if ((static_cast<unsigned>(scope.channels) & static_cast<unsigned>(scene_channels::placements)) == 0)
        return std::nullopt;
    membership_rect rectangle;
    if (scope_rectangle(scope.surfaces, rectangle) != exact_status::ok)
        return "could not place the seat window";
    const auto authored = whole_layout(whole.generation_owner());
    const khaoz::fp::FpScope fp;
    for (const auto& row : authored->children) {
        if (row.key.kind != "Placement")
            continue;
        const auto position = resource_pose(row.pose).point(fp, {});
        const auto* world = std::get_if<exact_point>(&position);
        if (!world || !rectangle.contains(horizontal(*world)))
            continue;
        const auto id = std::string(row.key.key);
        switch (compare_one_seat(fp, narrow, whole, *authored, row, *world)) {
        case seat_check::match:
            break;
        case seat_check::missing_placement:
            return "missing authored placement " + id;
        case seat_check::missing_binding:
            return "missing authored seat binding " + id;
        case seat_check::missing_support:
            return "missing authored seat answer " + id;
        case seat_check::no_raw_answer:
            return "no raw answer for authored seat " + id;
        case seat_check::narrow_differs:
            return "narrow differs from raw answer for authored seat " + id;
        case seat_check::whole_differs:
            return "whole differs from raw answer for authored seat " + id;
        }
    }
    return std::nullopt;
}

} // namespace map_window_oracle
