#include "terrain_canonical.hpp"

#include "map_text.hpp"
#include "paint_sources.hpp"
#include "plant_paint.hpp"
#include "space_geometry.hpp"
#include "terrain_boundary.hpp"
#include "terrain_byte_sizes.hpp"
#include "terrain_preparation.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cstddef>
#include <new>
#include <ranges>
#include <stdexcept>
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
namespace charge = terrain_byte_sizes;
static_assert(sizeof(terrain_canonical_face) <= charge::canonical);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(std::pmr::vector<terrain_canonical_face>) <= charge::vector);
static_assert(sizeof(const terrain_canonical_face*) <= charge::reference);

constexpr auto paint_role = static_cast<std::uint8_t>(surface_role::paint_override);

bool present(const space_patch_read& row) noexcept {
    return row.payload != nullptr && row.status == surface_patch_status::present;
}

auto surface_reads(const map_effective_view& view, std::string_view id) noexcept {
    return std::ranges::equal_range(view.reads, id, ordinal_less{}, [](const auto& row) { return row.key.surface_id; });
}

class capture {
  public:
    capture(const fp::FpScope& scope, const map_effective_view& view, const scene_acquisition_admission& admission,
            std::pmr::memory_resource& memory)
        : scope_(scope), view_(view), scene_(admission), admission_(admission.begin()), memory_(memory),
          chunks_(&memory) {}

    terrain_canonical run() {
        reserve_chunks();
        capture_patches();
        const auto wall_source_walks = capture_walls();
        std::size_t count = 0;
        for (const auto& chunk : chunks_)
            count += chunk.size();
        admission_.reserve(count * charge::reference);
        std::pmr::vector<const terrain_canonical_face*> order(&memory_);
        order.reserve(count);
        for (const auto& chunk : chunks_)
            for (const auto& row : chunk)
                order.push_back(&row);
        std::ranges::sort(order, {}, [](const auto* row) { return row->key; });
        const auto bytes = terrain_published_bytes(admission_);
        auto ownership = publish_terrain(admission_);
        const auto counts = scene_.counts();
        terrain_canonical result(std::move(ownership), std::move(chunks_), std::move(order));
        result.retained_bytes = bytes;
        result.peak_bytes = counts.peak_bytes;
        result.prepared_faces = counts.prepared_faces;
        result.wall_source_walks = wall_source_walks;
        return result;
    }

  private:
    void reserve_chunks() {
        std::size_t count = 0;
        for (const auto& row : view_.reads) {
            if (!present(row))
                continue;
            ++count;
            count +=
                static_cast<std::size_t>(std::ranges::count_if(row.payload->data().records, [&](const auto& record) {
                    return std::holds_alternative<wall_strip>(record.value) && view_.holds(row, record.id);
                }));
        }
        admission_.reserve(count * charge::vector);
        chunks_.reserve(count);
    }

    static std::uint64_t shape_bytes(std::size_t vertices, std::size_t faces, std::size_t fallback, std::size_t offsets,
                                     std::size_t name) noexcept {
        namespace storage = membership_byte_sizes;
        const auto used = vertices * (storage::exact_point + storage::lattice_address + storage::float3) +
                          faces * (storage::ground_face + storage::paint_coverage) + fallback * storage::fallback_cell +
                          offsets * storage::face_offset + name;
        return (used + storage::rank - 1) / storage::rank * storage::rank;
    }

    ground_shape compile(ground_surface surface, const surface_patch& patch,
                         scene_acquisition_admission::workspace& scratch) {
        const auto start = scratch.bytes();
        const auto geometry = [&] {
            return refusal(reason::geometry_not_representable)
                .surface_id(surface.id)
                .patch(patch.data().key)
                .operation("Compile");
        };
        const auto valid = terrain_value_or(validate_ground(surface, patch), geometry);
        const auto faces = static_cast<std::size_t>(count_faces(valid, cell_mask::all()));
        const auto fallback = list_fallback_cells(valid, cell_mask::all(), {});
        const auto& rectangle = patch.data().rectangle;
        const auto width = static_cast<std::size_t>(rectangle.width);
        const auto depth = static_cast<std::size_t>(rectangle.depth);
        const auto index = ((width + 1) * (depth + 1) + width * (depth + 1) + (width + 1) * depth) *
                           membership_byte_sizes::face_offset;
        const auto maximum = shape_bytes(3U * faces, faces, fallback, patch.data().cells.size() + 1, surface.id.size());
        scratch.reserve_compilation(faces, maximum + index);
        auto compiled = terrain_value_or(compile_ground(valid, {}, memory_), geometry);
        const auto& data = compiled.data();
        scratch.keep(start + shape_bytes(data.addresses.size(), data.faces.size(), data.fallback.size(),
                                         data.first_face.size(), data.key.surface_id.size()));
        return compiled;
    }

    void capture_patches() {
        auto workspace = admission_.subscope();
        std::pmr::vector<const effective_surface*> ordered(&memory_), painters(&memory_);
        const auto sources_count =
            static_cast<std::size_t>(std::ranges::count_if(view_.surfaces, [](const auto& surface) {
                return surface.ground.role == paint_role && surface.paint_target && !surface.pose;
            }));
        const auto physical_count = static_cast<std::size_t>(std::ranges::count_if(
            view_.surfaces, [](const auto& surface) { return surface.ground.role != paint_role; }));
        const auto scratch = (sources_count + physical_count) * charge::reference;
        workspace.reserve(scratch);
        ordered.reserve(physical_count);
        painters.reserve(sources_count);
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
        auto scratch = admission_.subscope();
        const auto local = compile(surface.ground, patch, scratch);
        auto geometry = local.data();
        std::pmr::vector<paint_coverage> materials(&memory_);
        for (const auto* source : sources)
            for (const auto& read : surface_reads(view_, source->ground.id))
                if (present(read)) {
                    if (materials.empty() && !geometry.paint.empty()) {
                        scratch.reserve(geometry.paint.size() * membership_byte_sizes::paint_coverage);
                        materials.reserve(geometry.paint.size());
                        materials.assign(geometry.paint.begin(), geometry.paint.end());
                    }
                    auto paint_scratch = scratch.subscope();
                    auto painter = source->ground;
                    painter.role = static_cast<std::uint8_t>(surface_role::support_floor);
                    painter.paint_priority = 0;
                    const auto regions = compile(painter, *read.payload, paint_scratch);
                    if (auto error =
                            apply_compiled_world_paint(geometry, read.payload->data(), regions.data(), materials))
                        reject(*error);
                }

        const auto pose = pose_for(surface.pose);
        std::optional<posed_patch> posed;
        if (pose && !geometry.exact.empty()) {
            scratch.reserve(geometry.exact.size() *
                                (membership_byte_sizes::exact_point + membership_byte_sizes::float3) +
                            geometry.faces.size() * membership_byte_sizes::ground_face);
            auto transformed = terrain_value_or(transform_patch(scope_, geometry, pose_ptr(pose), memory_), [&] {
                return refusal(reason::geometry_not_representable)
                    .surface_id(surface.ground.id)
                    .patch(patch.data().key)
                    .operation("TransformPatch");
            });
            if (transformed)
                posed.emplace(std::move(*transformed));
        }
        if (posed)
            geometry = posed->data();
        if (!materials.empty())
            geometry.paint = materials;
        const auto role =
            geometry.role == surface_role::ceiling ? terrain_face_role::ceiling : terrain_face_role::floor;
        const auto key = patch.data().key;
        const auto bytes = charge::canonical * geometry.faces.size();
        admission_.reserve(bytes);
        auto& rows = chunks_.emplace_back();
        rows.reserve(geometry.faces.size());
        for (std::size_t i = 0; i < geometry.faces.size(); ++i) {
            const auto& face = geometry.faces[i];
            rows.push_back({{key.surface_id, key, face.slot_cell, face.parent, face.child, boundary_side::front},
                            role,
                            face.a,
                            face.b,
                            face.c,
                            face.normal,
                            paint::triangle_of(geometry, face),
                            geometry.paint[i],
                            geometry.anchor});
        }
    }

    std::size_t capture_walls() {
        struct keyed_record {
            const record_ref* key;
            const boundary_chain* chain;
        };
        const auto reference = [](const keyed_record& row) { return *row.key; };
        const auto before = [](record_ref a, record_ref b) { return compare_record_ref(a, b) < 0; };
        std::size_t strip_count = 0;
        for (const auto& read : view_.reads)
            if (present(read))
                strip_count +=
                    static_cast<std::size_t>(std::ranges::count_if(read.payload->data().records, [&](const auto& row) {
                        return std::holds_alternative<wall_strip>(row.value) && view_.holds(read, row.id);
                    }));
        if (strip_count == 0)
            return 0;
        auto workspace = admission_.subscope();
        std::pmr::vector<const topology_record*> strips(&memory_);
        static_assert(sizeof(const topology_record*) <= charge::reference);
        workspace.reserve(strip_count * charge::reference);
        strips.reserve(strip_count);
        for (const auto& read : view_.reads)
            if (present(read))
                for (const auto& row : read.payload->data().records)
                    if (std::holds_alternative<wall_strip>(row.value) && view_.holds(read, row.id))
                        strips.push_back(&row);
        std::ranges::sort(strips, ordinal_less{}, &topology_record::id);

        std::pmr::vector<keyed_record> chains(&memory_);
        constexpr auto chain_lookup_bytes = 2U * charge::reference;
        static_assert(sizeof(keyed_record) <= chain_lookup_bytes);
        if (!view_.record_index) {
            workspace.reserve(2U * strips.size() * chain_lookup_bytes);
            chains.reserve(2U * strips.size());
            for (const auto* row : strips) {
                const auto& strip = *std::get_if<wall_strip>(&row->value);
                chains.push_back({&strip.lower_chain, nullptr});
                chains.push_back({&strip.upper_chain, nullptr});
            }
            std::ranges::sort(chains, before, reference);
            for (const auto& read : view_.reads)
                if (present(read))
                    for (const auto& row : read.payload->data().records)
                        if (const auto* chain = std::get_if<boundary_chain>(&row.value);
                            chain && view_.holds(read, row.id))
                            for (auto& match :
                                 std::ranges::equal_range(chains, record_ref{row.id, read.key}, before, reference))
                                match.chain = chain;
        }
        const auto find = [&](record_ref key) -> const boundary_chain* {
            if (view_.record_index) {
                const auto lookup = view_.record(key);
                return lookup.record ? std::get_if<boundary_chain>(&lookup.record->value) : nullptr;
            }
            const auto row = std::ranges::lower_bound(chains, key, before, reference);
            if (row == chains.end() || compare_record_ref(reference(*row), key) != 0)
                return nullptr;
            return row->chain;
        };
        terrain_wall_sources sources(workspace, memory_, strips.size());
        for (const auto* row : strips) {
            const auto& strip = *std::get_if<wall_strip>(&row->value);
            sources.add(find(strip.lower_chain));
            sources.add(find(strip.upper_chain));
        }
        sources.index();
        for (const auto* row : strips) {
            const auto& strip = *std::get_if<wall_strip>(&row->value);
            const auto* lower = find(strip.lower_chain);
            const auto* upper = find(strip.upper_chain);
            if (!lower || !upper)
                reject(refusal(reason::reference_missing).record_id(row->id));
            auto& rows = chunks_.emplace_back();
            capture_terrain_wall(scope_, view_, row->id, strip, *lower, *upper, sources, admission_, rows, memory_);
        }
        return sources.walks();
    }

    const fp::FpScope& scope_;
    const map_effective_view& view_;
    const scene_acquisition_admission& scene_;
    scene_acquisition_admission::workspace admission_;
    std::pmr::memory_resource& memory_;
    std::pmr::vector<std::pmr::vector<terrain_canonical_face>> chunks_;
};

} // namespace

terrain_canonical_result capture_terrain(const map_effective_view& view, const scene_acquisition_admission& admission,
                                         bool terrain, std::pmr::memory_resource& memory) noexcept {
    try {
        if (!terrain) {
            const auto counts = admission.counts();
            terrain_canonical result{{},
                                     std::pmr::vector<std::pmr::vector<terrain_canonical_face>>(&memory),
                                     std::pmr::vector<const terrain_canonical_face*>(&memory)};
            result.peak_bytes = counts.peak_bytes;
            result.prepared_faces = counts.prepared_faces;
            return result;
        }
        if (!view.witness.complete)
            return refusal(reason::reference_missing);
        const fp::FpScope scope;
        return capture(scope, view, admission, memory).run();
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::geometry_not_representable);
    } catch (const not_exact&) {
        return refusal(reason::geometry_not_representable);
    }
}

} // namespace khaoz::worlddata::map
