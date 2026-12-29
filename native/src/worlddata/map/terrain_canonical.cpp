#include "terrain_canonical.hpp"

#include "map_text.hpp"
#include "paint_sources.hpp"
#include "plant_paint.hpp"
#include "scene_metadata_bytes.hpp"
#include "space_geometry.hpp"
#include "terrain_admission.hpp"
#include "terrain_boundary.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <new>
#include <ranges>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {

std::strong_ordering terrain_face_key::operator<=>(const terrain_face_key& other) const noexcept {
    if (const auto order = ordinal_compare(owner, other.owner); order != 0)
        return order <=> 0;
    if (patch.has_value() != other.patch.has_value())
        return patch.has_value() <=> other.patch.has_value();
    if (patch)
        if (const auto order = key_compare(*patch, *other.patch); order != 0)
            return order <=> 0;
    return std::tie(primitive, parent, child, side) <=>
           std::tie(other.primitive, other.parent, other.child, other.side);
}

namespace {

using reason = refusal_reason;

constexpr auto paint_role = static_cast<std::uint8_t>(surface_role::paint_override);

bool present(const space_patch_read& row) noexcept {
    return row.payload != nullptr && row.status == surface_patch_status::present;
}

auto surface_reads(const map_effective_view& view, std::string_view id) noexcept {
    return std::ranges::equal_range(view.reads, id, ordinal_less{}, [](const auto& row) { return row.key.surface_id; });
}

class capture {
  public:
    capture(const fp::FpScope& scope, const map_effective_view& view, terrain_allowance limits,
            std::pmr::memory_resource& memory)
        : scope_(scope), view_(view), admission_(limits), memory_(memory), rows_(&memory) {}

    terrain_canonical run(bool terrain) {
        admission_.reserve(512);
        const auto start = admission_.bytes();
        if (terrain) {
            reserve_surfaces();
            capture_patches();
            capture_walls();
            admission_.reserve(8U * rows_.size());
            std::ranges::sort(rows_, {}, &terrain_canonical_face::key);
            admission_.complete(start, terrain_canonical_row_bytes * rows_.size());
        }
        return {std::move(rows_), admission_.bytes(), admission_.peak(), admission_.faces()};
    }

  private:
    void reserve_surfaces() {
        const auto patch_count = static_cast<std::uint64_t>(std::ranges::count_if(view_.reads, present));
        const auto surface_count = view_.surfaces.size();
        std::uint64_t metadata = 128U + 128U * surface_count + 64U * patch_count;
        if (surface_count != 0)
            metadata += 8U * std::bit_ceil(std::max(std::size_t{4}, surface_count));
        for (const auto& surface : view_.surfaces)
            if (surface.indoor)
                metadata += 8U * surface.indoor->domain_tags.size();
        admission_.reserve(metadata);
        const auto capacity_difference = [](std::size_t count) -> std::uint64_t {
            return count == 0 ? 0 : std::bit_ceil(std::max(std::size_t{4}, count)) - std::max(std::size_t{4}, count);
        };
        for (const auto& row : view_.reads) {
            if (!present(row))
                continue;
            const auto& patch = row.payload->data();
            const auto size = terrain_value(scene_patch_bytes(patch), refusal(reason::geometry_not_representable));
            admission_.reserve(static_cast<std::uint64_t>(size) -
                               8U * (capacity_difference(patch.corner_dependencies.size()) +
                                     capacity_difference(patch.edge_subdivisions.size())));
        }
    }

    ground_shape compile(ground_surface surface, const surface_patch& patch) {
        const auto start = admission_.bytes();
        const auto geometry = refusal(reason::geometry_not_representable)
                                  .surface_id(surface.id)
                                  .patch(patch.data().key)
                                  .operation("Compile");
        const auto valid = terrain_value(validate_ground(surface, patch), geometry);
        const auto count = count_faces(valid, cell_mask::all());
        admission_.compilation(static_cast<std::uint64_t>(count));
        const auto subdivisions = 16U * static_cast<std::uint64_t>(patch.data().rectangle.width) *
                                  static_cast<std::uint64_t>(patch.data().rectangle.depth);
        admission_.reserve(subdivisions);
        auto result = terrain_value(compile_ground(valid, {}, memory_), geometry);
        admission_.release(subdivisions);
        admission_.complete(start, paint::preparation_bytes::compiled(result.data()));
        return result;
    }

    void capture_patches() {
        std::pmr::vector<const effective_surface*> ordered(&memory_), painters(&memory_);
        for (const auto& surface : view_.surfaces)
            if (surface.ground.role != paint_role)
                ordered.push_back(&surface);
            else if (surface.paint_target && !surface.pose)
                painters.push_back(&surface);
        std::ranges::sort(ordered, ordinal_less{}, [](const auto* s) { return s->ground.id; });
        std::ranges::sort(painters, [](const auto* a, const auto* b) {
            if (const auto order = ordinal_compare(*a->paint_target, *b->paint_target); order != 0)
                return order < 0;
            if (a->ground.paint_priority != b->ground.paint_priority)
                return a->ground.paint_priority < b->ground.paint_priority;
            return ordinal_less{}(b->ground.id, a->ground.id);
        });
        for (const auto* surface : ordered) {
            const auto sources = std::ranges::equal_range(painters, surface->ground.id, ordinal_less{},
                                                          [](const auto* row) { return *row->paint_target; });
            const std::span<const effective_surface* const> matching(sources.begin(), sources.end());
            for (const auto& read : surface_reads(view_, surface->ground.id))
                if (present(read))
                    capture_patch(*surface, *read.payload, matching);
        }
    }

    void capture_patch(const effective_surface& surface, const surface_patch& patch,
                       std::span<const effective_surface* const> sources) {
        const auto start = admission_.bytes();
        const auto local = compile(surface.ground, patch);
        auto geometry = local.data();
        const auto inventory = paint::preparation_bytes::compiled(geometry);
        std::pmr::vector<paint_coverage> materials(&memory_);
        for (const auto* source : sources)
            for (const auto& read : surface_reads(view_, source->ground.id))
                if (present(read)) {
                    const auto override_start = admission_.bytes();
                    admission_.reserve(2U * inventory);
                    auto painter = source->ground;
                    painter.role = static_cast<std::uint8_t>(surface_role::support_floor);
                    painter.paint_priority = 0;
                    const auto regions = compile(painter, *read.payload);
                    if (materials.empty())
                        materials.assign(geometry.paint.begin(), geometry.paint.end());
                    if (auto error =
                            apply_compiled_world_paint(geometry, read.payload->data(), regions.data(), materials))
                        reject(*error);
                    admission_.complete(override_start, inventory);
                    admission_.release(inventory);
                }

        const auto pose = pose_for(surface.pose);
        std::optional<posed_patch> posed;
        if (pose && !geometry.exact.empty()) {
            const auto pose_start = admission_.bytes();
            admission_.reserve(2U * inventory);
            const auto error = refusal(reason::geometry_not_representable)
                                   .surface_id(surface.ground.id)
                                   .patch(patch.data().key)
                                   .operation("TransformPatch");
            auto transformed = terrain_value(transform_patch(scope_, geometry, pose_ptr(pose), memory_), error);
            if (transformed)
                posed.emplace(std::move(*transformed));
            admission_.complete(pose_start, inventory);
            admission_.release(inventory);
        }
        if (posed)
            geometry = posed->data();
        if (!materials.empty())
            geometry.paint = materials;
        const auto role =
            geometry.role == surface_role::ceiling ? terrain_face_role::ceiling : terrain_face_role::floor;
        const auto key = patch.data().key;
        for (std::size_t i = 0; i < geometry.faces.size(); ++i) {
            admission_.reserve(terrain_canonical_row_bytes);
            const auto& face = geometry.faces[i];
            rows_.push_back({{key.surface_id, key, face.slot_cell, face.parent, face.child, boundary_side::front},
                             role,
                             face.a,
                             face.b,
                             face.c,
                             face.normal,
                             paint::triangle_of(geometry, face),
                             geometry.paint[i],
                             geometry.anchor});
        }
        admission_.complete(start, terrain_canonical_row_bytes * geometry.faces.size());
    }

    void capture_walls() {
        struct keyed_record {
            record_ref key;
            const topology_record* row;
        };
        const auto before = [](record_ref a, record_ref b) { return compare_record_ref(a, b) < 0; };
        std::pmr::vector<keyed_record> chains(&memory_);
        std::pmr::vector<const topology_record*> strips(&memory_);
        for (const auto& read : view_.reads)
            if (present(read))
                for (const auto& row : read.payload->data().records) {
                    if (std::holds_alternative<boundary_chain>(row.value))
                        chains.push_back({{row.id, read.key}, &row});
                    else if (std::holds_alternative<wall_strip>(row.value))
                        strips.push_back(&row);
                }
        std::ranges::sort(chains, before, &keyed_record::key);
        std::ranges::sort(strips, ordinal_less{}, [](const auto* row) { return row->id; });
        const auto find = [&](record_ref key) -> const boundary_chain* {
            const auto row = std::ranges::lower_bound(chains, key, before, &keyed_record::key);
            if (row == chains.end() || compare_record_ref(row->key, key) != 0)
                return nullptr;
            return &std::get<boundary_chain>(row->row->value);
        };
        for (const auto* record : strips) {
            const auto& strip = std::get<wall_strip>(record->value);
            const auto* lower = find(strip.lower_chain);
            const auto* upper = find(strip.upper_chain);
            if (!lower || !upper)
                reject(refusal(reason::reference_missing).record_id(record->id));
            capture_terrain_wall(scope_, view_, *record, *lower, *upper, admission_, rows_, memory_);
        }
    }

    const fp::FpScope& scope_;
    const map_effective_view& view_;
    terrain_admission admission_;
    std::pmr::memory_resource& memory_;
    std::pmr::vector<terrain_canonical_face> rows_;
};

} // namespace

terrain_canonical_result capture_terrain(const map_effective_view& view, terrain_allowance limits, bool terrain,
                                         std::pmr::memory_resource& memory) noexcept {
    try {
        if (!view.witness.complete)
            return refusal(reason::reference_missing);
        const fp::FpScope scope;
        return capture(scope, view, limits, memory).run(terrain);
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const not_exact&) {
        return refusal(reason::geometry_not_representable);
    }
}

} // namespace khaoz::worlddata::map
