#include "terrain_seam.hpp"

#include "ground_vertices.hpp"
#include "map_text.hpp"
#include "space_geometry.hpp"
#include "terrain_byte_sizes.hpp"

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
constexpr std::uint64_t seam_source_failure_bytes = 2048;

bool prepared_bytes_refused(const refusal& detail) noexcept {
    return detail.reason == reason::work_capacity_exceeded && detail.budget().view() == "MaxPreparedBytes";
}

exact_xz world(const effective_surface& surface, lattice_address address) {
    exact_xz point;
    require(frame_world(surface.ground.frame, address, point));
    return point;
}

terrain_boundary_addresses edge_vertices(const membership_patch_geometry& geometry, const surface_edge_ref& edge,
                                         const effective_surface& authored, std::string_view side,
                                         std::pmr::memory_resource& memory) {
    const auto surface = authored.ground.id;
    const bool first_mismatch = edge.from.surface_id != surface;
    if (first_mismatch || edge.to.surface_id != surface)
        reject(
            refusal(reason::authored_value_mismatch)
                .patch(edge.patch)
                .surface_id(first_mismatch ? edge.from.surface_id : edge.to.surface_id)
                .field_path(refusal_text(std::string(side) + (first_mismatch ? ".From.SurfaceId" : ".To.SurfaceId"))));
    const auto from = world(authored, edge.from.address), to = world(authored, edge.to.address);
    const bool vertical = from.x == to.x;
    if (from == to || (!vertical && from.z != to.z))
        reject(refusal(reason::surface_seam_edge_invalid).patch(edge.patch).surface_id(surface).field_path(side));
    auto result = terrain_edge_addresses(geometry, edge.from.address, edge.to.address, memory);
    const bool missing_first = !result.contains(edge.from.address);
    if (missing_first || !result.contains(edge.to.address))
        reject(refusal(reason::surface_seam_vertex_undeclared)
                   .patch(edge.patch)
                   .surface_id(surface)
                   .address(missing_first ? edge.from.address : edge.to.address)
                   .field_path(refusal_text(std::string(side) + (missing_first ? ".From" : ".To"))));
    return result;
}

bool same_vertex(const lattice_vertex& first, const lattice_vertex& second) noexcept {
    return first.surface_id == second.surface_id && first.address == second.address;
}

bool covers(const terrain_boundary_addresses& addresses, const terrain_boundary_addresses& vertices) {
    return std::ranges::equal(addresses, vertices);
}

} // namespace

membership_patch_geometry terrain_seam_sources::source::geometry(const fp::FpScope& scope) const {
    if (ground)
        return membership_patch_geometry(scope, *ground, anchor, subdivisions);
    reject(refusal(reason::geometry_not_representable).patch(patch->data().key));
}

terrain_seam_sources::terrain_seam_sources(const map_effective_view& view, std::pmr::memory_resource& memory,
                                           scene_acquisition_admission::workspace* admission)
    : view_(view), memory_(memory) {
    if (admission != nullptr)
        admission_.emplace(admission->subscope());
}

bool terrain_seam_sources::patch_less::operator()(patch_key_view first, patch_key_view second) const noexcept {
    return key_compare(first, second) < 0;
}

void terrain_seam_sources::reserve(std::uint64_t bytes) {
    if (admission_)
        admission_->reserve(bytes);
}

terrain_seam_sources::source* terrain_seam_sources::find_or_add(patch_key_view key) {
    constexpr std::uint64_t source_bytes = 320;
    static_assert(!membership_byte_sizes::release_container_layout ||
                  sizeof(std::pair<const patch_key_view, source>) <= source_bytes - terrain_byte_sizes::tree_links);
    if (sources_) {
        const auto found = sources_->find(key);
        if (found != sources_->end())
            return &found->second;
    }
    const auto* surface = view_.surface(key.surface_id);
    const auto* read = view_.read(key);
    if (!surface || !read || read->status != surface_patch_status::present || read->payload == nullptr)
        return nullptr;
    const auto make_table = [&]() -> auto& {
        reserve(source_bytes);
        return sources_.emplace(&memory_);
    };
    auto& sources = sources_ ? *sources_ : make_table();
    reserve(source_bytes);
    const auto row =
        sources.try_emplace(key, surface, read->payload, terrain_boundary_bytes(read->payload->data()), memory_);
    return &row.first->second;
}

std::uint64_t terrain_seam_sources::boundary_bytes(patch_key_view key) {
    const auto* row = find_or_add(key);
    return row == nullptr ? terrain_byte_sizes::seam_vertex + terrain_byte_sizes::tree_links : row->boundary_bytes;
}

const terrain_seam_sources::source* terrain_seam_sources::read(const fp::FpScope& scope, patch_key_view key) {
    auto* row = find_or_add(key);
    if (row == nullptr)
        return nullptr;
    if (row->failure)
        reject(*row->failure);
    require(row->precision);
    if (!row->ground) {
        try {
            const auto error = [&] {
                return refusal(reason::geometry_not_representable).surface_id(key.surface_id).patch(key);
            };
            const auto valid = terrain_value_or(validate_ground(row->surface->ground, *row->patch), error);
            const auto anchored = submission_anchor_of(valid);
            if (const auto* precision = std::get_if<exact_status>(&anchored))
                require(*precision);
            const auto anchor = terrain_value_or(anchored, error);
            const auto& patch = row->patch->data();
            if (!patch.edge_subdivisions.empty() && row->subdivisions.empty()) {
                reserve(4U * patch.cells.size());
                row->subdivisions.resize(4U * patch.cells.size());
                const auto width = static_cast<std::size_t>(patch.rectangle.width);
                for (const auto& edge : patch.edge_subdivisions) {
                    const auto cell = static_cast<std::size_t>(edge.z) * width + static_cast<std::size_t>(edge.x);
                    row->subdivisions[4U * cell + edge.edge] = static_cast<std::uint8_t>(edge.segments);
                }
            }
            check_terrain_boundary(membership_patch_geometry(scope, valid, anchor, row->subdivisions), memory_);
            row->anchor = anchor;
            row->ground.emplace(valid);
        } catch (const not_exact& error) {
            row->precision = error.status;
            throw;
        } catch (refusal_error& error) {
            if (prepared_bytes_refused(error.detail))
                throw;
            // The cached refusal retains its typed fields after the seam workspace ends.
            reserve(seam_source_failure_bytes);
            row->failure.emplace(std::move(error.detail));
            reject(*row->failure);
        }
    }
    return row;
}

bool validate_terrain_seam(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                           const surface_seam& seam, std::pmr::memory_resource& memory,
                           std::pmr::vector<refusal>* findings) {
    terrain_seam_sources sources(view, memory);
    return validate_terrain_seam(scope, sources, id, seam, memory, findings);
}

bool validate_terrain_seam(const fp::FpScope& scope, terrain_seam_sources& sources, std::string_view id,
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
        const auto* first = sources.read(scope, seam.first.patch);
        const auto* second = seam.first.patch == seam.second.patch ? first : sources.read(scope, seam.second.patch);
        if (!first)
            add(refusal(reason::patch_unavailable).patch(seam.first.patch).field_path("First.Patch"));
        if (!second)
            add(refusal(reason::patch_unavailable).patch(seam.second.patch).field_path("Second.Patch"));
        if (!first || !second)
            return false;

        const auto left_source = first->geometry(scope);
        const auto first_edge = edge_vertices(left_source, seam.first, *first->surface, "First", memory);
        std::optional<membership_patch_geometry> right_source;
        if (first != second)
            right_source.emplace(second->geometry(scope));
        const auto& right_geometry = right_source ? *right_source : left_source;
        std::optional<terrain_boundary_addresses> other_edge;
        if (first != second || !same_vertex(seam.first.from, seam.second.from) ||
            !same_vertex(seam.first.to, seam.second.to))
            other_edge.emplace(edge_vertices(right_geometry, seam.second, *second->surface, "Second", memory));
        const auto& second_edge = other_edge ? *other_edge : first_edge;
        terrain_boundary_addresses first_pairs(&memory), second_pairs(&memory);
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
            const auto left = first_edge.contains(pair.first.address)
                                  ? terrain_boundary_point(left_source, pair.first.address)
                                  : std::nullopt;
            const auto right = second_edge.contains(pair.second.address)
                                   ? terrain_boundary_point(right_geometry, pair.second.address)
                                   : std::nullopt;
            const auto a = left ? exact_xz{left->x, left->z} : world(*first->surface, pair.first.address);
            const auto b = right ? exact_xz{right->x, right->z} : world(*second->surface, pair.second.address);
            if (a != b)
                add(indexed(reason::surface_seam_position_mismatch, true));
            const bool first_repeat = !first_pairs.insert(pair.first.address).second;
            if (first_repeat || !second_pairs.insert(pair.second.address).second)
                add(indexed(reason::identity_duplicate, first_repeat));
            if (!left || !right)
                add(indexed(reason::surface_seam_vertex_undeclared, !left));
            else if (left->y != right->y)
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
        if (prepared_bytes_refused(error.detail))
            throw;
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
        terrain_seam_sources owners(view, memory);
        std::int32_t index = 0;
        for (const auto& dependency : patch.data().corner_dependencies) {
            const auto position = index++;
            const auto* owner = owners.read(scope, dependency.owner);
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
            const auto expected = world(*owner->surface, dependency.address);
            if (horizontal(dependent.exact) != expected)
                findings.push_back(
                    indexed(reason::surface_seam_position_mismatch).cell_x(dependency.x).cell_z(dependency.z));
            const auto vertices = terrain_boundary_range(owner->geometry(scope), dependency.address, dependency.address,
                                                         expected, expected, memory);
            const auto vertex = vertices.find(dependency.address);
            if (vertex == vertices.end())
                findings.push_back(indexed(reason::surface_seam_vertex_undeclared));
            else if (dependent.exact.y != vertex->second.y)
                findings.push_back(indexed(reason::geometry_vertex_height_mismatch));
        }
    } catch (const not_exact&) {
        findings.push_back(overflow);
    } catch (const refusal_error& error) {
        if (prepared_bytes_refused(error.detail))
            throw;
        findings.push_back(error.detail);
    }
}

} // namespace khaoz::worlddata::map
