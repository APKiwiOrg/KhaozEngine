#include "effective_annotations.hpp"

#include "effective_annotation_geometry.hpp"
#include "map_text.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <limits>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::vector<const effective_child*> annotation_children(std::span<const effective_child> children) {
    std::vector<const effective_child*> rows;
    for (const auto& child : children)
        if (child.key.kind == "WaterMedium" || child.key.kind == "WaterBody" || child.key.kind == "Light") {
            if (!child.payload)
                reject(refusal(reason::prefab_state_unreadable));
            rows.push_back(&child);
        }
    std::ranges::sort(rows, [](const auto* first, const auto* second) {
        if (first->key.kind != second->key.kind)
            return first->key.kind < second->key.kind;
        return ordinal_less{}(first->key.key, second->key.key);
    });
    return rows;
}

std::size_t water_point_count(const water_domain& domain) {
    constexpr auto limit = std::numeric_limits<std::size_t>::max();
    if (domain.rects.size() > limit / 4)
        reject(refusal(reason::out_of_memory));
    auto count = 4 * domain.rects.size();
    for (auto ring : domain.rings) {
        if (ring.size() > limit - count)
            reject(refusal(reason::out_of_memory));
        count += ring.size();
    }
    return count;
}

effective_water_corners corners(const fp::FpScope& scope, const water_body& body, const resource_pose& pose,
                                exact_value height) {
    const auto& domain = body.domain;
    const auto unit = domain.frame.cell_unit_metres;
    exact_value cell_unit;
    require_annotation_exact(exact_value::make(unit.numerator, unit.denominator, cell_unit));
    effective_water_corners result{body.id, {}};
    result.points.reserve(water_point_count(domain));
    const auto add = [&](lattice_address address) {
        exact_xz local;
        require_annotation_exact(world(cell_unit, false, address, local));
        if (domain.frame.rows == row_direction::negative_z)
            require_annotation_exact(local.z.negate(local.z));
        result.points.push_back(annotation_geometry(pose.point(scope, {local.x, height, local.z})));
    };
    for (const auto& rect : domain.rects)
        for (const auto address : std::array<lattice_address, 4>{{{rect.min_x, rect.min_z, 1},
                                                                  {rect.max_x, rect.min_z, 1},
                                                                  {rect.max_x, rect.max_z, 1},
                                                                  {rect.min_x, rect.max_z, 1}}})
            add(address);
    for (const auto ring : domain.rings)
        for (const auto address : ring)
            add(address);
    return result;
}

const water_block& water_from(const root_block* block) {
    if (!block)
        reject(refusal(reason::prefab_state_unreadable));
    return static_cast<const water_block&>(*block);
}

void append_water(const fp::FpScope& scope, std::optional<effective_annotation_water>& result,
                  const effective_annotation_frames& frames, const std::optional<effective_authored_water>& authored,
                  std::span<const effective_child* const> rows) {
    if (authored)
        result.emplace(effective_annotation_water{
            {authored->media.begin(), authored->media.end()}, {authored->bodies.begin(), authored->bodies.end()}, {}});
    std::set<std::string_view> seen;
    for (const auto* child : rows) {
        const auto& payload = child->payload->value;
        if (const auto* medium = std::get_if<prefab_medium_child>(&payload)) {
            if (!result)
                result.emplace();
            const auto media = water_from(medium->water.get()).media();
            result->media.insert(result->media.end(), media.begin(), media.end());
        }
    }
    for (const auto* child : rows) {
        const auto* water = std::get_if<prefab_water_child>(&child->payload->value);
        if (!water)
            continue;
        if (!result)
            result.emplace();
        for (const auto& body : water_from(water->water.get()).bodies()) {
            const auto* frame = frames.find("WaterBody", body.id);
            if (!frame)
                reject(refusal(reason::prefab_state_unreadable));
            const resource_pose pose(*frame);
            const auto local = exact_annotation_value(body.surface_y);
            auto row = body;
            row.surface_y = annotation_geometry(pose.height(scope, local)).to_single();
            result->bodies.push_back(row);
            auto points = corners(scope, body, pose, local);
            if (!seen.insert(body.id).second)
                reject(refusal(reason::prefab_state_unreadable));
            result->corners.push_back(std::move(points));
        }
    }
}

void append_light(const fp::FpScope& scope, std::vector<effective_annotation_light>& result,
                  std::set<std::string_view>& ids, prefab_light light, const effective_transform* frame) {
    auto point = exact_point{exact_annotation_value(light.position.x), exact_annotation_value(light.position.y),
                             exact_annotation_value(light.position.z)};
    if (frame) {
        point = annotation_geometry(resource_pose(*frame).point(scope, point));
        light.radius = static_cast<float>(static_cast<double>(light.radius) * frame->scale);
    }
    if (!ids.insert(light.id).second)
        reject(refusal(reason::prefab_state_unreadable));
    light.position = {point.x.to_single(), point.y.to_single(), point.z.to_single()};
    result.push_back({std::move(light), point});
}

} // namespace

effective_annotation_geometry_result
build_effective_annotation_geometry(const effective_annotation_geometry_input& input) noexcept {
    try {
        const fp::FpScope scope;
        const effective_annotation_frames frames(input.transforms);
        const auto rows = annotation_children(input.children);
        effective_annotation_geometry output;
        append_water(scope, output.water, frames, input.water, rows);
        std::set<std::string_view> light_ids;
        for (const auto& light : input.lights) {
            const auto* frame = frames.find("Light", light.id);
            if (!frame && light.owner && light.owner->kind == "Placement")
                frame = frames.find("Placement", light.owner->id);
            append_light(scope, output.lights, light_ids, light, frame);
        }
        for (const auto* child : rows)
            if (const auto* light = std::get_if<prefab_light>(&child->payload->value)) {
                const auto* frame = frames.find("Light", light->id);
                if (!frame)
                    reject(refusal(reason::prefab_state_unreadable));
                append_light(scope, output.lights, light_ids, *light, frame);
            }
        return output;
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
