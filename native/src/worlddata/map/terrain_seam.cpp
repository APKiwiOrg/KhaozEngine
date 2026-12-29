#include "terrain_seam.hpp"

#include "ground_vertices.hpp"
#include "map_text.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct source_edge {
    const effective_surface* surface;
    terrain_boundary_vertices vertices;
};

std::optional<source_edge> read_source(const fp::FpScope& scope, const map_effective_view& view, patch_key_view key,
                                       std::pmr::memory_resource& memory) {
    const auto* surface = view.surface(key.surface_id);
    const auto found = view.read(key);
    if (!surface || !found || found->status != surface_patch_status::present || found->payload == nullptr)
        return std::nullopt;
    return source_edge{surface, terrain_boundary(scope, surface->ground, *found->payload, memory)};
}

exact_xz world(const effective_surface& surface, lattice_address address) {
    exact_xz point;
    require(frame_world(surface.ground.frame, address, point));
    return point;
}

terrain_boundary_vertices edge_vertices(const surface_edge_ref& edge, const source_edge& source, std::string_view side,
                                        std::pmr::memory_resource& memory) {
    const auto surface = source.surface->ground.id;
    const bool first_mismatch = edge.from.surface_id != surface;
    if (first_mismatch || edge.to.surface_id != surface)
        reject(
            refusal(reason::authored_value_mismatch)
                .patch(edge.patch)
                .surface_id(first_mismatch ? edge.from.surface_id : edge.to.surface_id)
                .field_path(refusal_text(std::string(side) + (first_mismatch ? ".From.SurfaceId" : ".To.SurfaceId"))));
    const auto from = world(*source.surface, edge.from.address), to = world(*source.surface, edge.to.address);
    const bool vertical = from.x == to.x;
    if (from == to || (!vertical && from.z != to.z))
        reject(refusal(reason::surface_seam_edge_invalid).patch(edge.patch).surface_id(surface).field_path(side));
    terrain_boundary_vertices result(&memory);
    for (const auto& [key, value] : source.vertices) {
        const bool on_edge = vertical ? value.x == from.x && between(value.z, from.z, to.z)
                                      : value.z == from.z && between(value.x, from.x, to.x);
        if (on_edge)
            result.emplace(key, value);
    }
    const bool missing_first = !result.contains(edge.from.address);
    if (missing_first || !result.contains(edge.to.address))
        reject(refusal(reason::surface_seam_vertex_undeclared)
                   .patch(edge.patch)
                   .surface_id(surface)
                   .address(missing_first ? edge.from.address : edge.to.address)
                   .field_path(refusal_text(std::string(side) + (missing_first ? ".From" : ".To"))));
    return result;
}

using address_set = std::pmr::set<lattice_address, terrain_address_less>;

bool covers(const address_set& addresses, const terrain_boundary_vertices& vertices) {
    return addresses.size() == vertices.size() &&
           std::ranges::equal(addresses, vertices, {}, std::identity{}, [](const auto& row) { return row.first; });
}

} // namespace

bool validate_terrain_seam(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                           const surface_seam& seam, std::pmr::memory_resource& memory,
                           std::pmr::vector<refusal>* findings) {
    bool valid = true;
    const auto add = [&](refusal finding) {
        valid = false;
        if (findings != nullptr) {
            if (!finding.has(refusal_field::record_id))
                finding.record_id(id);
            findings->push_back(finding);
        }
    };
    try {
        const auto first = read_source(scope, view, seam.first.patch, memory);
        const auto other =
            seam.first.patch == seam.second.patch ? std::nullopt : read_source(scope, view, seam.second.patch, memory);
        const auto& second = seam.first.patch == seam.second.patch ? first : other;
        if (!first)
            add(refusal(reason::patch_unavailable).patch(seam.first.patch).field_path("First.Patch"));
        if (!second)
            add(refusal(reason::patch_unavailable).patch(seam.second.patch).field_path("Second.Patch"));
        if (!first || !second)
            return false;

        const auto first_edge = edge_vertices(seam.first, *first, "First", memory);
        const auto second_edge = edge_vertices(seam.second, *second, "Second", memory);
        address_set first_pairs(&memory), second_pairs(&memory);
        const auto first_id = first->surface->ground.id, second_id = second->surface->ground.id;
        std::int32_t index = 0;
        for (const auto& pair : seam.pairs) {
            const auto position = index++;
            const auto path = "Pairs[" + std::to_string(position) + "]";
            const bool mismatch = pair.first.surface_id != first_id;
            if (mismatch || pair.second.surface_id != second_id) {
                add(refusal(reason::authored_value_mismatch)
                        .surface_id(mismatch ? pair.first.surface_id : pair.second.surface_id)
                        .patch(mismatch ? seam.first.patch : seam.second.patch)
                        .index(position)
                        .field_path(refusal_text(path + (mismatch ? ".First.SurfaceId" : ".Second.SurfaceId"))));
                continue;
            }
            const auto indexed = [&](reason kind, bool on_first) {
                return refusal(kind)
                    .index(position)
                    .address(on_first ? pair.first.address : pair.second.address)
                    .surface_id(on_first ? first_id : second_id)
                    .field_path(refusal_text(path));
            };
            if (world(*first->surface, pair.first.address) != world(*second->surface, pair.second.address))
                add(indexed(reason::surface_seam_position_mismatch, true));
            const bool first_repeat = !first_pairs.insert(pair.first.address).second;
            if (first_repeat || !second_pairs.insert(pair.second.address).second)
                add(indexed(reason::identity_duplicate, first_repeat));
            const auto left = first_edge.find(pair.first.address), right = second_edge.find(pair.second.address);
            if (left == first_edge.end() || right == second_edge.end())
                add(indexed(reason::surface_seam_vertex_undeclared, left == first_edge.end()));
            else if (left->second.y != right->second.y)
                add(indexed(reason::geometry_vertex_height_mismatch, true));
        }
        const bool first_incomplete = !covers(first_pairs, first_edge);
        if (first_incomplete || !covers(second_pairs, second_edge))
            add(refusal(reason::geometry_vertex_sequence_invalid)
                    .surface_id(first_incomplete ? first_id : second_id)
                    .actual_count(
                        static_cast<std::int64_t>(first_incomplete ? first_pairs.size() : second_pairs.size()))
                    .expected_count(
                        static_cast<std::int64_t>(first_incomplete ? first_edge.size() : second_edge.size()))
                    .field_path("Pairs"));
    } catch (const not_exact&) {
        add(refusal(reason::geometry_not_representable).operation("Validate"));
    } catch (const refusal_error& error) {
        add(error.detail);
    }
    return valid;
}

void validate_terrain_corner_dependencies(const fp::FpScope& scope, const map_effective_view& view,
                                          const surface_patch& patch, std::pmr::vector<refusal>& findings,
                                          std::pmr::memory_resource& memory) {
    const auto key = patch.data().key;
    const auto* surface = view.surface(key.surface_id);
    if (!surface) {
        findings.push_back(
            refusal(reason::reference_missing).patch(key).surface_id(key.surface_id).field_path("Key.SurfaceId"));
        return;
    }
    const auto overflow =
        refusal(reason::geometry_not_representable).patch(key).operation("ValidateCornerDependencies");
    try {
        const auto ground = terrain_value(validate_ground(surface->ground, patch), overflow);
        const vertex_builder builder(scope, ground, terrain_value(submission_anchor_of(ground), overflow));
        const auto key_less = [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; };
        std::pmr::map<patch_key_view, std::optional<source_edge>, decltype(key_less)> owners(key_less, &memory);
        std::int32_t index = 0;
        for (const auto& dependency : patch.data().corner_dependencies) {
            const auto position = index++;
            auto [row, fresh] = owners.try_emplace(dependency.owner);
            if (fresh) {
                auto value = read_source(scope, view, dependency.owner, memory);
                if (value)
                    row->second.emplace(std::move(*value));
            }
            const auto& owner = row->second;
            const auto indexed = [&](reason kind) {
                return refusal(kind)
                    .patch(key)
                    .expected_patch(dependency.owner)
                    .address(dependency.address)
                    .index(position);
            };
            if (!owner) {
                findings.push_back(indexed(reason::patch_unavailable));
                continue;
            }
            ground_vertex dependent;
            if (!builder.corner({dependency.x, dependency.z}, dependent))
                reject(overflow);
            if (horizontal(dependent.exact) != world(*owner->surface, dependency.address))
                findings.push_back(
                    indexed(reason::surface_seam_position_mismatch).cell_x(dependency.x).cell_z(dependency.z));
            const auto vertex = owner->vertices.find(dependency.address);
            if (vertex == owner->vertices.end())
                findings.push_back(indexed(reason::surface_seam_vertex_undeclared));
            else if (dependent.exact.y != vertex->second.y)
                findings.push_back(indexed(reason::geometry_vertex_height_mismatch));
        }
    } catch (const not_exact&) {
        findings.push_back(overflow);
    } catch (const refusal_error& error) {
        findings.push_back(error.detail);
    }
}

} // namespace khaoz::worlddata::map
