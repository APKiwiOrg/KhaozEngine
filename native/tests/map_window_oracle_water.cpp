#include "map_window_oracle_water.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_refusals.hpp"

#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/water_body.hpp"
#include "worlddata/map/water_scoped.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <memory_resource>
#include <set>
#include <sstream>
#include <tuple>

namespace map_window_oracle {
namespace {

scene_acquisition_result dependency(const scoped_scene& scene, const scene_scope& window) {
    return whole_view(scene.generation_owner(), scene.product_owner(), window.surfaces);
}

bool same_boundary(const water_cell_boundary* first, const water_cell_boundary* second) {
    if (!first || !second)
        return first == second;
    return first->owner == second->owner && first->role == second->role;
}

bool same_region(const water_cell_region& first, const water_cell_region& second) {
    if (first.kind != second.kind || first.triangles != second.triangles)
        return false;
    if (!first.fragment || !second.fragment)
        return first.fragment == second.fragment;
    return first.fragment->space == second.fragment->space &&
           same_boundary(first.fragment->lower, second.fragment->lower) &&
           same_boundary(first.fragment->upper, second.fragment->upper);
}

bool same_cell(const water_resource_cell& first, const water_resource_cell& second) {
    const auto key = [](const auto& row) {
        return std::tuple{row.key.body,
                          row.key.space,
                          row.key.address,
                          std::bit_cast<std::uint32_t>(row.level),
                          row.medium,
                          row.material,
                          std::bit_cast<std::uint32_t>(row.wade_speed_scale)};
    };
    return key(first) == key(second) && std::ranges::equal(first.regions, second.regions, same_region);
}

std::optional<std::string> compare_authored_water(const scoped_scene& whole, const scene_scope& scope,
                                                  const water_scoped_result& actual,
                                                  const water_scoped_result& expected,
                                                  const water_work_limits& limits) {
    const auto& product = whole.product();
    const auto& annotations = product.annotations().water;
    if (!annotations)
        return std::nullopt;
    const authored_topology raw(product.context().source(), scope.surfaces);
    const auto complete = product.bind_building_intent(raw.view());
    const khaoz::fp::FpScope fp;
    const auto rect = scene_discovery_bounds(scope);
    water_exact_storage storage(*std::pmr::new_delete_resource());
    const water_geometry::bounds draw{{storage.from_double(rect.min_x), storage.from_double(rect.min_z)},
                                      {storage.from_double(rect.max_x), storage.from_double(rect.max_z)}};
    const auto visible = [&](const water_scoped_result& answer, std::string_view id) {
        return std::ranges::any_of(answer.visible, [&](auto index) { return answer.acquired[index].key.body == id; });
    };
    const auto hits = [&](const water_region_geometry& geometry) {
        for (const auto& region : geometry.regions)
            for (const auto& triangle : region.triangles) {
                const auto widen = [](exact_point point) { return wide_point::from(point).xz(); };
                const std::array polygon{widen(triangle[0]), widen(triangle[1]), widen(triangle[2])};
                water_exact_storage scratch(*std::pmr::new_delete_resource());
                const auto clip = water_geometry::clip_to_rect(scratch, polygon, draw);
                if (water_geometry::signed_area(scratch, clip).sign() != 0)
                    return true;
            }
        return false;
    };

    for (const auto* body : product.context().water_sources()) {
        const bool given = visible(actual, body->id);
        const bool wanted = visible(expected, body->id);
        if (given && wanted)
            continue;
        const auto corners = std::ranges::find(annotations->corners, body->id, &effective_water_corners::id);
        if (corners != annotations->corners.end() && !corners->points.empty()) {
            const auto x = std::ranges::minmax(corners->points, {}, &exact_point::x);
            const auto z = std::ranges::minmax(corners->points, {}, &exact_point::z);
            if (x.min.x.to_double(fp) > rect.max_x || x.max.x.to_double(fp) < rect.min_x ||
                z.min.z.to_double(fp) > rect.max_z || z.max.z.to_double(fp) < rect.min_z)
                continue;
        }
        const auto transforms = product.transforms();
        const auto at = std::ranges::find_if(
            transforms, [&](const auto& row) { return row.kind == "WaterBody" && row.owner_id == body->id; });
        const auto pose = at == transforms.end() ? std::nullopt : std::optional(resource_pose(at->pose));
        const water_body_input input{*body, annotations->media, pose_ptr(pose)};
        const auto compiled = compile_water_body(fp, complete, input, limits);
        if (const auto* failure = std::get_if<refusal>(&compiled))
            return "authored water " + std::string(body->id) +
                   " refused reason=" + std::to_string(static_cast<unsigned>(failure->reason));
        const auto& geometry = std::get<water_body_geometry>(compiled);
        if (geometry.status != water_body_status::complete)
            return "authored water " + std::string(body->id) + " refused " +
                   std::string(water_body_status_name(geometry.status));
        if (hits(geometry.regions))
            return "missing authored water " + std::string(body->id) +
                   (given    ? " whole"
                    : wanted ? " narrow"
                             : " narrow and whole");
    }
    return std::nullopt;
}

} // namespace

std::optional<comparison> compare_water(const open_map& map, const scene_acquisition_result& narrow,
                                        const scene_acquisition_result& whole, const scene_scope& scope,
                                        compared_content& compared) {
    if ((static_cast<unsigned>(scope.channels) & static_cast<unsigned>(scene_channels::water)) == 0 ||
        !whole.scene->product().annotations().water)
        return std::nullopt;
    constexpr auto wide = std::numeric_limits<std::int32_t>::max();
    const water_work_limits limits{wide, wide, wide, wide, wide, wide, wide, {wide, wide, wide, wide, wide, wide}};
    auto witness = std::make_shared<scene_witness>();
    witness->complete_for_scope = true;
    const auto expected = compile_water_scoped(map, *whole.scene, std::move(witness),
                                               {.scope = scope, .limits = limits, .dependency_provider = dependency});
    const auto actual =
        compile_water_scoped(map, *narrow.scene, std::make_shared<scene_witness>(narrow.witness), {.scope = scope});
    if (expected.status != scoped_scene_status::complete_for_scope) {
        const auto reason = expected.finding ? std::to_string(static_cast<unsigned>(expected.finding->reason))
                                             : std::to_string(static_cast<unsigned>(expected.status));
        const auto same = actual.status == expected.status && valid_window_refusal(expected.status) &&
                          actual.finding.has_value() == expected.finding.has_value() &&
                          (!actual.finding || (actual.finding->reason == expected.finding->reason &&
                                               valid_window_refusal(expected.finding->reason)));
        return comparison{same ? outcome::whole_refusal : outcome::difference,
                          "whole water refused reason=" + reason,
                          {},
                          "water " + reason};
    }
    if (actual.status != expected.status) {
        std::ostringstream text;
        text << "water status narrow=" << static_cast<unsigned>(actual.status) << " whole=Complete";
        if (actual.finding)
            text << " reason=" << static_cast<unsigned>(actual.finding->reason)
                 << " budget=" << actual.finding->budget().view();
        return comparison{actual.status == scoped_scene_status::capacity_exceeded ? outcome::narrow_limit
                                                                                  : outcome::difference,
                          text.str()};
    }
    if (auto missing = compare_authored_water(*whole.scene, scope, actual, expected, limits))
        return comparison{outcome::difference, std::move(*missing)};
    std::size_t row = 0;
    std::set<std::string_view> bodies;
    while (row < actual.visible.size() && row < expected.visible.size() &&
           same_cell(actual.acquired[actual.visible[row]], expected.acquired[expected.visible[row]])) {
        if (bodies.insert(actual.acquired[actual.visible[row]].key.body).second)
            ++compared[compared_kind::water_bodies];
        ++row;
    }
    if (row == actual.visible.size() && row == expected.visible.size())
        return std::nullopt;
    std::ostringstream text;
    const auto describe = [&](const water_scoped_result& answer) {
        text << '(' << answer.visible.size() << ")=";
        if (row == answer.visible.size()) {
            text << "<absent>";
            return;
        }
        const auto& cell = answer.acquired[answer.visible[row]];
        text << cell.key.body << '/' << cell.key.address.x << '/' << cell.key.address.z
             << " regions=" << cell.regions.size();
    };
    text << "water cell[" << row << "] narrow";
    describe(actual);
    text << " whole";
    describe(expected);
    return comparison{outcome::difference, text.str()};
}

} // namespace map_window_oracle
