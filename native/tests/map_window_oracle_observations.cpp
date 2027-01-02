#include "map_window_oracle_observations.hpp"

#include "map_window_oracle_content.hpp"
#include "map_window_oracle_seats.hpp"

#include "worlddata/map/roof_evaluation.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>
#include <numeric>
#include <set>
#include <sstream>
#include <string_view>
#include <tuple>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

bool contains(const scene_box& box, double x, double z) {
    return box.min_x <= x && x <= box.max_x && box.min_z <= z && z <= box.max_z;
}

auto placement_pose(const effective_resolved_placement& row) {
    const auto& point = row.presentation.position;
    return std::tuple{std::bit_cast<std::uint32_t>(point.x), std::bit_cast<std::uint32_t>(point.y),
                      std::bit_cast<std::uint32_t>(point.z), std::bit_cast<std::uint32_t>(row.presentation.yaw_radians),
                      std::bit_cast<std::uint32_t>(row.presentation.scale)};
}

auto visible_placements(const scoped_scene& scene, const scene_box& draw) {
    std::vector<const effective_resolved_placement*> rows;
    for (const auto& placement : scene.product().seating().placements) {
        const auto& point = placement.presentation.position;
        if (contains(draw, point.x, point.z))
            rows.push_back(&placement);
    }
    return rows;
}

std::optional<std::string> compare_seats(const scoped_scene& narrow, const scoped_scene& whole,
                                         std::span<const effective_resolved_placement* const> visible,
                                         const membership_rect& physical, compared_content& compared) {
    const auto& given = narrow.product().seating().supports;
    const auto& wanted = whole.product().seating().supports;
    for (const auto* placement : visible) {
        const auto left = std::ranges::find(given, placement->id, &effective_placement_support::id);
        const auto right = std::ranges::find(wanted, placement->id, &effective_placement_support::id);
        if (left == given.end() && right == wanted.end())
            continue;
        if (left == given.end() || right == wanted.end() || !same_seat(left->answer.result, right->answer.result))
            return "different visible seat " + std::string(placement->id);
        const auto& point = placement->presentation.position;
        const auto status = right->answer.result.status();
        if ((status == support_status::supported || status == support_status::legacy_fallback) &&
            window_contains(physical, point.x, point.z))
            ++compared[compared_kind::seats];
    }
    return std::nullopt;
}

std::optional<std::string> compare_placements(const scoped_scene& narrow, const scoped_scene& whole,
                                              const scene_box& draw, const membership_rect& physical,
                                              compared_content& compared) {
    const auto actual = visible_placements(narrow, draw);
    const auto expected = visible_placements(whole, draw);
    const auto same = [](const auto* left, const auto* right) {
        return left->id == right->id && left->asset == right->asset && left->kind == right->kind &&
               left->number == right->number && std::ranges::equal(left->tags, right->tags) &&
               placement_pose(*left) == placement_pose(*right);
    };
    const auto mismatch = std::ranges::mismatch(actual, expected, same);
    if (mismatch.in1 == actual.end() && mismatch.in2 == expected.end())
        return compare_seats(narrow, whole, actual, physical, compared);
    const auto describe = [](const auto& at, const auto& end) {
        if (at == end)
            return std::string("<absent>");
        const auto& point = (*at)->presentation.position;
        std::ostringstream text;
        text << (*at)->id << '@' << std::hexfloat << point.x << ',' << point.y << ',' << point.z;
        return text.str();
    };
    return "placement narrow=" + describe(mismatch.in1, actual.end()) +
           " whole=" + describe(mismatch.in2, expected.end());
}

template <typename Rows, typename Value>
auto visible_annotations(const Rows& rows, const scene_box& draw, Value value) {
    using item = typename Rows::value_type;
    std::vector<decltype(value(std::declval<const item&>()))> result;
    for (const auto& row : rows)
        if (contains(draw, row.point.x.to_single(), row.point.z.to_single()))
            result.push_back(value(row));
    return result;
}

template <typename Rows>
std::optional<std::string> annotation_delta(std::string_view kind, const Rows& narrow, const Rows& whole) {
    const auto mismatch = std::ranges::mismatch(narrow, whole);
    if (mismatch.in1 == narrow.end() && mismatch.in2 == whole.end())
        return std::nullopt;
    std::ostringstream text;
    text << kind << '[' << mismatch.in1 - narrow.begin() << "] narrow=";
    if (mismatch.in1 != narrow.end())
        text << std::get<0>(*mismatch.in1);
    else
        text << "<absent>";
    text << " whole=";
    if (mismatch.in2 != whole.end())
        text << std::get<0>(*mismatch.in2);
    else
        text << "<absent>";
    return text.str();
}

std::optional<std::string> compare_annotations(const scoped_scene& narrow, const scoped_scene& whole,
                                               const scene_box& draw, const membership_rect& physical,
                                               compared_content& compared) {
    const auto light = [](const effective_annotation_light& row) {
        const auto& value = row.value;
        const auto vector = [](const prefab_vector& v) { return std::tuple{v.x, v.y, v.z}; };
        const auto owner = value.owner
                               ? std::optional(std::tuple{value.owner->scope, value.owner->kind, value.owner->id})
                               : std::nullopt;
        const auto shadow =
            value.shadow_exclusion
                ? std::optional(std::tuple{
                      value.shadow_exclusion->kind, value.shadow_exclusion->radius,
                      value.shadow_exclusion->min ? std::optional(vector(*value.shadow_exclusion->min)) : std::nullopt,
                      value.shadow_exclusion->max ? std::optional(vector(*value.shadow_exclusion->max)) : std::nullopt,
                      value.shadow_exclusion->margin})
                : std::nullopt;
        return std::tuple{value.id, row.point, vector(value.colour), value.intensity, value.radius, value.cast_shadows,
                          owner,    shadow};
    };
    const auto lights = visible_annotations(narrow.product().annotations().lights, draw, light);
    if (auto delta =
            annotation_delta("light", lights, visible_annotations(whole.product().annotations().lights, draw, light)))
        return delta;
    for (const auto& row : lights) {
        const auto& point = std::get<1>(row);
        if (physical.contains({point.x, point.z}))
            ++compared[compared_kind::lights];
    }
    const auto marker = [](const effective_marker& row) {
        const auto face = row.height ? row.height->face : std::optional<support_face_key>{};
        return std::tuple{row.value->id, row.point, std::bit_cast<std::uint32_t>(row.yaw), row.instance, face};
    };
    const auto markers = visible_annotations(narrow.product().markers().markers, draw, marker);
    if (auto delta =
            annotation_delta("marker", markers, visible_annotations(whole.product().markers().markers, draw, marker)))
        return delta;
    for (const auto& row : markers) {
        const auto& point = std::get<1>(row);
        if (physical.contains({point.x, point.z}))
            ++compared[compared_kind::markers];
    }
    return std::nullopt;
}

std::array<float, 5> axis(float lower, float upper) {
    return {lower, std::nextafter(lower, upper), std::midpoint(lower, upper), std::nextafter(upper, lower), upper};
}

auto roof_rows(const roof_observation& answer, const std::vector<const effective_resolved_placement*>& placements) {
    std::vector<std::tuple<std::string_view, bool, bool, bool, bool>> result;
    for (const auto& row : answer.rows) {
        if (std::ranges::find(placements, row.roof, [](const auto* placement) { return placement->id; }) !=
            placements.end())
            result.emplace_back(row.roof, row.colour_visible, row.cast_shadows, row.camera_boom_blocks,
                                row.sky_picking_blocks);
    }
    return result;
}

std::string_view prepare_status_name(roof_prepare_status status) {
    switch (status) {
    case roof_prepare_status::complete_for_scope:
    case roof_prepare_status::whole_world_complete:
        return "Complete";
    case roof_prepare_status::invalid:
        return "Invalid";
    case roof_prepare_status::capacity_exceeded:
        return "CapacityExceeded";
    case roof_prepare_status::not_representable:
        return "NotRepresentable";
    }
    return "Unknown";
}

comparison rooms_not_prepared(const roof_prepare_result& narrow, const roof_prepare_result& whole) {
    std::ostringstream text;
    text << "room preparation";
    const auto add = [&](std::string_view side, const roof_prepare_result& answer) {
        text << side << prepare_status_name(answer.status());
        if (const auto& why = answer.reason())
            text << ':' << static_cast<unsigned>(why->detail.reason);
    };
    add(" narrow=", narrow);
    add(" whole=", whole);
    if (narrow.status() == roof_prepare_status::capacity_exceeded)
        return {outcome::narrow_limit, text.str()};
    if (narrow.status() != whole.status() || whole.status() != roof_prepare_status::not_representable)
        return {outcome::difference, text.str()};
    return {outcome::whole_refusal, text.str(), {}, "rooms NotRepresentable"};
}

std::optional<comparison> compare_rooms_and_roofs(const scoped_scene& narrow, const scoped_scene& whole,
                                                  const scene_scope& scope, bool includes_placements,
                                                  compared_content& compared) {
    const auto narrow_view = narrow.surface_view();
    const auto whole_view = whole.surface_view();
    const auto actual =
        roof_evaluation_buffer::prepare({narrow_view, narrow.product().roofs().intent, {}, true, false});
    const roof_scene_limits unlimited{std::numeric_limits<std::uint64_t>::max(),
                                      std::numeric_limits<std::uint64_t>::max()};
    const auto expected =
        roof_evaluation_buffer::prepare({whole_view, whole.product().roofs().intent, unlimited, true, false});
    if (!actual.buffer || !expected.buffer)
        return rooms_not_prepared(actual, expected);
    roof_evaluation_scratch narrow_scratch(*actual.buffer);
    roof_evaluation_scratch whole_scratch(*expected.buffer);
    const auto narrow_placements = includes_placements ? visible_placements(narrow, scope.draw)
                                                       : std::vector<const effective_resolved_placement*>{};
    const auto whole_placements = includes_placements ? visible_placements(whole, scope.draw)
                                                      : std::vector<const effective_resolved_placement*>{};
    std::vector<std::string_view> required_roofs;
    for (const auto roof : whole.product().roofs().intent.roofs)
        if (std::ranges::find(whole_placements, roof.id, [](const auto* placement) { return placement->id; }) !=
            whole_placements.end())
            required_roofs.push_back(roof.id);
    const auto& window = scope.surfaces;
    std::set<std::string_view> rooms;
    for (const float x : axis(window.minimum.x, window.maximum.x))
        for (const float z : axis(window.minimum.z, window.maximum.z))
            for (const float y : {-1.0F, 1.0F, 2.0F, 4.0F, 8.0F}) {
                const membership_frame_point point{window.frame, x, y, z};
                const auto left = actual.buffer->evaluate(point, roof_mode::automatic, narrow_scratch);
                const auto right = expected.buffer->evaluate(point, roof_mode::automatic, whole_scratch);
                for (const auto id : required_roofs) {
                    const auto has = [&](const roof_observation& answer) {
                        return std::ranges::find(answer.rows, id, &roof_intent_row::roof) != answer.rows.end();
                    };
                    if (!has(left) || !has(right))
                        return comparison{outcome::difference, "missing authored roof " + std::string(id)};
                }
                const auto point_status_equal = left.status == right.status && left.space == right.space;
                const auto state =
                    left.status == membership_status::capacity_exceeded ? outcome::narrow_limit : outcome::difference;
                const auto roof_rows_equal = roof_rows(left, narrow_placements) == roof_rows(right, whole_placements);
                if (point_status_equal && roof_rows_equal && state != outcome::narrow_limit) {
                    if (right.status == membership_status::resolved && right.space) {
                        const auto* witness = whole_view.record_witness(*right.space);
                        const auto found = witness ? whole_view.record(witness->reference).record : nullptr;
                        const auto* room = found ? std::get_if<space_record>(&found->value) : nullptr;
                        if (room && room->kind == space_kind::room && rooms.insert(*right.space).second)
                            ++compared[compared_kind::rooms];
                    }
                    continue;
                }
                std::ostringstream text;
                text << (point_status_equal ? "roof" : "room") << " at " << std::hexfloat << x << ',' << y << ',' << z
                     << " narrow=" << static_cast<unsigned>(left.status) << ':' << left.space.value_or("<none>")
                     << " whole=" << static_cast<unsigned>(right.status) << ':' << right.space.value_or("<none>");
                return comparison{state, text.str()};
            }
    compared[compared_kind::roofs] += required_roofs.size();
    return std::nullopt;
}

} // namespace

std::optional<comparison> compare_observations(const scoped_scene& narrow, const scoped_scene& whole,
                                               const scene_scope& scope, compared_content& compared) {
    const auto asks = [&](scene_channels channel) {
        return (static_cast<unsigned>(scope.channels) & static_cast<unsigned>(channel)) != 0;
    };
    membership_rect physical;
    if (scope_rectangle(scope.surfaces, physical) != exact_status::ok)
        return comparison{outcome::difference, "could not place the physical rectangle"};
    if (asks(scene_channels::placements)) {
        if (auto difference = compare_placements(narrow, whole, scope.draw, physical, compared))
            return comparison{outcome::difference, std::move(*difference)};
    }
    if (asks(scene_channels::annotations)) {
        if (auto difference = compare_annotations(narrow, whole, scope.draw, physical, compared))
            return comparison{outcome::difference, std::move(*difference)};
    }
    if (asks(scene_channels::rooms) || asks(scene_channels::water))
        return compare_rooms_and_roofs(narrow, whole, scope, asks(scene_channels::placements), compared);
    return std::nullopt;
}

} // namespace map_window_oracle
