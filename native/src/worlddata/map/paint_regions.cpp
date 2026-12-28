#include "paint_regions.hpp"

#include "map_text.hpp"
#include "map_write.hpp"
#include "paint_target_cells.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <map>
#include <new>

namespace khaoz::worlddata::map {
namespace {

using namespace paint;
using reason = refusal_reason;

class paint_memory final : public std::pmr::memory_resource {
  public:
    explicit paint_memory(std::size_t allowance) noexcept : allowance_(allowance) {}

    void claim(std::size_t bytes) {
        if (bytes > allowance_ - used_) {
            demand_ = bytes > std::numeric_limits<std::size_t>::max() - used_ ? std::numeric_limits<std::size_t>::max()
                                                                              : used_ + bytes;
            throw std::bad_alloc{};
        }
        used_ += bytes;
    }

    void release(std::size_t bytes) noexcept { used_ -= bytes; }

    [[nodiscard]] bool refused() const noexcept { return demand_ != 0; }

    [[nodiscard]] refusal detail() const noexcept {
        constexpr auto maximum = static_cast<std::size_t>(std::numeric_limits<std::int64_t>::max());
        auto error = refusal(reason::work_capacity_exceeded);
        error.budget("MaxPreparedBytes")
            .actual_count(static_cast<std::int64_t>(std::min(demand_, maximum)))
            .limit(static_cast<std::int64_t>(std::min(allowance_, maximum)));
        return error;
    }

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        claim(bytes);
        return std::pmr::get_default_resource()->allocate(bytes, alignment);
    }

    void do_deallocate(void* data, std::size_t bytes, std::size_t alignment) override {
        std::pmr::get_default_resource()->deallocate(data, bytes, alignment);
        release(bytes);
    }

    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

    std::size_t allowance_;
    std::size_t used_{};
    std::size_t demand_{};
};

paint_region_result with_capacity(refusal first, refusal capacity) noexcept {
    if (first.reason == reason::out_of_memory || capacity.reason == reason::out_of_memory)
        return refusal(reason::out_of_memory);
    return paint_capacity_refusal{std::move(first), std::move(capacity)};
}

struct candidate {
    const source* paint;
    polygon points;
    bounds box;
};

bool same_material(const paint_coverage& a, const paint_coverage& b) noexcept {
    return a.underlay == b.underlay && a.overlay == b.overlay && a.overlay_covers == b.overlay_covers &&
           a.feather == b.feather;
}

void check_conflicts(std::span<const candidate> candidates, arithmetic& math, work& charges,
                     std::pmr::memory_resource& memory) {
    std::pmr::vector<std::size_t> different(candidates.size(), &memory);
    auto end = candidates.size();
    for (auto i = end; i > 0;) {
        --i;
        if (i + 1 < candidates.size() &&
            !same_material(candidates[i].paint->material, candidates[i + 1].paint->material))
            end = i + 1;
        different[i] = end;
    }
    for (std::size_t i = 0; i < candidates.size(); ++i) {
        const auto& a = candidates[i];
        for (auto j = different[i]; j < candidates.size() && candidates[j].paint->priority == a.paint->priority;) {
            const auto& b = candidates[j];
            if (same_material(a.paint->material, b.paint->material)) {
                j = different[j];
                continue;
            }
            ++j;
            charges.pair();
            if (overlaps(math, a.box, b.box) && area_sign(math, intersect(math, {a.points, b.points}, memory)) > 0)
                reject(refusal(reason::surface_paint_priority_conflict)
                           .surface_id(a.paint->id)
                           .other_surface_id(b.paint->id)
                           .actual_integer(a.paint->priority));
        }
    }
}

void subtract(std::pmr::vector<polygon>& output, const polygon& piece, const candidate& owner, arithmetic& math,
              polygon_count& count, std::pmr::memory_resource& memory) {
    const auto& cutter = owner.points;
    polygon inside(piece, &memory);
    for (std::size_t i = 0; i < cutter.size() && inside.size() >= 3; ++i) {
        const auto a = cutter[i];
        const auto b = cutter[(i + 1) % cutter.size()];
        auto outside = half_plane(math, inside, a, b, -1, memory);
        normalize(math, outside);
        if (area_sign(math, outside) > 0) {
            count.add(outside.size());
            output.push_back(std::move(outside));
        }
        inside = half_plane(math, inside, a, b, 1, memory);
    }
}

std::pmr::vector<polygon> visible(const candidate& entry, std::span<const candidate> accepted, arithmetic& math,
                                  work& charges, std::pmr::memory_resource& memory) {
    std::pmr::vector<polygon> pieces(&memory);
    pieces.push_back(polygon(entry.points, &memory));
    for (const auto& owner : accepted) {
        std::pmr::vector<polygon> remaining(&memory);
        polygon_count count;
        for (auto& piece : pieces) {
            charges.pair();
            if (overlaps(math, polygon_bounds(math, piece), owner.box)) {
                subtract(remaining, piece, owner, math, count, memory);
            } else {
                count.add(piece.size());
                remaining.push_back(std::move(piece));
            }
            charges.polygons(count);
        }
        pieces = std::move(remaining);
        if (pieces.empty())
            break;
    }
    return pieces;
}

void partition(paint_region_set& result, const target_face& face, std::span<const face_pair> pairs,
               std::span<const source> sources, work& charges, paint_memory& memory) {
    arithmetic math(memory);
    std::pmr::vector<candidate> candidates(&memory);
    polygon_count clipped;
    for (const auto& pair : pairs) {
        const auto& row = sources[pair.second];
        charges.pair();
        auto points = intersect(math, {row.points, face.parent}, memory);
        normalize(math, points);
        if (area_sign(math, points) == 0)
            continue;
        clipped.add(points.size());
        charges.polygons(clipped);
        const auto box = polygon_bounds(math, points);
        candidates.push_back({&row, std::move(points), box});
    }
    check_conflicts(candidates, math, charges, memory);

    std::pmr::vector<candidate> accepted(&memory);
    polygon_count kept;
    for (const auto& entry : candidates) {
        for (auto& piece : visible(entry, accepted, math, charges, memory)) {
            kept.add(piece.size());
            charges.polygons(kept);
            const auto box = polygon_bounds(math, piece);
            accepted.push_back({entry.paint, std::move(piece), box});
        }
    }
    for (const auto& entry : accepted) {
        const auto& paint = *entry.paint;
        memory.claim(paint.id.size() + 1 + entry.points.size() * sizeof(exact_point));
        paint_region region{face.key.slot_x,  face.key.slot_z, face.face.slot_cell,
                            face.face.parent, face.face.child, std::string(paint.id),
                            paint.priority,   paint.material,  {}};
        region.polygon.reserve(entry.points.size());
        for (const auto& point : entry.points)
            region.polygon.push_back(lift(math, face.triangle, point));
        charges.emit(region.polygon.size());
        if (result.regions.size() == result.regions.capacity()) {
            const auto old = result.regions.capacity();
            const auto next = old == 0 ? std::size_t{1} : 2 * old;
            memory.claim(next * sizeof(paint_region));
            result.regions.reserve(next);
            memory.release(old * sizeof(paint_region));
        }
        result.regions.push_back(std::move(region));
    }
}

std::string digest(const fp::FpScope& scope, const paint_region_set& result) {
    sha256_stream hash;
    std::string scratch;
    form_writer out(scope, scratch, member_order::written, hash);
    out.array([&] {
        out.text("kemap/paint-regions/1");
        for (const auto& region : result.regions)
            out.array([&] {
                out.text(result.target);
                out.text(result.target);
                with_signed_decimal(region.slot_x, [&](auto text) { out.text(text); });
                with_signed_decimal(region.slot_z, [&](auto text) { out.text(text); });
                out.integer(region.primitive);
                out.integer(region.parent);
                out.integer(region.child);
                out.integer(0);
                out.text(region.paint_id);
                out.integer(region.priority);
                out.integer(region.material.underlay);
                out.integer(region.material.overlay);
                out.boolean(region.material.overlay_covers);
                out.boolean(region.material.feather);
                for (const auto& point : region.polygon)
                    out.array([&] {
                        for (const auto coordinate : {point.x, point.y, point.z}) {
                            with_signed_decimal(coordinate.numerator(), [&](auto text) { out.text(text); });
                            with_signed_decimal(coordinate.denominator(), [&](auto text) { out.text(text); });
                        }
                    });
            });
    });
    out.flush();
    return hex_text(hash.digest());
}

using paint_refs = std::pmr::map<std::string_view, const effective_surface*, ordinal_less>;

void select_paints(const map_effective_view& view, std::string_view target, paint_refs& refs) {
    for (const auto& surface : view.surfaces) {
        const auto is_paint = surface.ground.role == static_cast<std::uint8_t>(surface_role::paint_override);
        if (is_paint && surface.paint_target == target && (!view.has_effective_context || surface.pose))
            refs.try_emplace(surface.ground.id, &surface);
        if (!is_paint && surface.ground.paint_priority != 0)
            reject(refusal(reason::surface_paint_priority_misplaced)
                       .surface_id(surface.ground.id)
                       .field_path("PaintPriority")
                       .actual_integer(surface.ground.paint_priority));
    }
}

std::int64_t patch_faces(const ground_surface& surface, const surface_patch& patch, const cell_mask& cells) {
    return count_faces(take(validate_ground(surface, patch)), cells);
}

std::pmr::vector<source_input> source_inputs(const map_effective_view& view, const paint_refs& refs, work& charges,
                                             paint_memory& memory, std::int64_t& count) {
    const auto patch_count = std::ranges::count_if(view.reads, [&](const auto& read) {
        return read.status == surface_patch_status::present && refs.contains(read.key.surface_id);
    });
    require_count(patch_count, charges.limits.context_patches, "MaxContextPatches");

    std::pmr::vector<source_input> inputs(&memory);
    inputs.reserve(static_cast<std::size_t>(patch_count));
    for (const auto& read : view.reads) {
        const auto found = refs.find(read.key.surface_id);
        if (read.status != surface_patch_status::present || found == refs.end())
            continue;
        const auto* surface = found->second;
        const auto& patch = acquired(read);
        auto adapter = surface->ground;
        adapter.role = static_cast<std::uint8_t>(surface_role::support_floor);
        adapter.paint_priority = 0;
        count += patch_faces(adapter, patch, cell_mask::all());
        inputs.push_back({surface, &patch});
    }
    require_count(count, charges.limits.source_faces_per_bound, "MaxSourceFacesPerBound");
    require_count(count, charges.limits.context_faces, "MaxContextFaces");
    return inputs;
}

void compile(const fp::FpScope& scope, const map_effective_view& view, const effective_surface& target,
             const paint_refs& refs, paint_region_set& result, work& charges, paint_memory& memory) {
    arithmetic math(memory);
    std::int64_t paint_count{};
    const auto inputs = source_inputs(view, refs, charges, memory, paint_count);
    const auto sources = capture_sources(scope, inputs, math, charges, memory);
    const auto paint_slots = static_cast<std::int64_t>(inputs.size());
    const auto cells =
        find_target_cells(math, target, sources, view.reads, charges.limits.context_patches - paint_slots, memory);
    if (!cells)
        refuse_unmeasured("MaxContextPatches", charges.limits.context_patches);
    require_count(paint_slots + static_cast<std::int64_t>(cells->size()), charges.limits.context_patches,
                  "MaxContextPatches");
    std::int64_t target_count = 0;
    for (const auto& row : *cells)
        target_count += patch_faces(target.ground, acquired(*row.read), row.cells);
    require_count(target_count, charges.limits.source_faces_per_bound, "MaxSourceFacesPerBound");
    require_count(target_count + paint_count, charges.limits.context_faces, "MaxContextFaces");
    const auto faces = capture_targets(scope, target, *cells, math, memory);
    const auto pairs = candidate_pairs(math, faces, sources, charges.remaining_pairs(), memory);
    if (!pairs)
        refuse_unmeasured("MaxPairChecks", charges.limits.pair_checks);
    const auto candidates = std::span(*pairs);
    for (std::size_t start = 0; start < candidates.size();) {
        const auto face = candidates[start].first;
        auto end = start + 1;
        while (end < candidates.size() && candidates[end].first == face)
            ++end;
        partition(result, faces[face], candidates.subspan(start, end - start), sources, charges, memory);
        start = end;
    }
}

} // namespace

paint_region_result compile_paint_regions(const map_effective_view& view, std::string_view target_id,
                                          const space_refinement_limits& limits, paint_allowance allowance) noexcept {
    paint_memory memory(allowance.prepared_bytes);
    try {
        if (view.status != space_acquire_status::complete) {
            auto error = refusal(reason::acquisition_incomplete);
            error.surface_id(target_id).acquire_status(static_cast<std::uint8_t>(view.status)).field_path("Status");
            if (allowance.acquired_capacity)
                return with_capacity(std::move(error), *allowance.acquired_capacity);
            return error;
        }
        if (allowance.acquired_capacity)
            reject(*allowance.acquired_capacity);
        if (std::ranges::find(view.scope.roles, surface_role::paint_override) == view.scope.roles.end())
            reject(refusal(reason::acquisition_incomplete)
                       .surface_id(target_id)
                       .acquire_status(static_cast<std::uint8_t>(view.status))
                       .field_path("Scope.Roles"));
        const auto* target = view.surface(target_id);
        if (target == nullptr || target->ground.role == static_cast<std::uint8_t>(surface_role::paint_override))
            reject(refusal(target == nullptr ? reason::reference_missing : reason::surface_paint_target_invalid)
                       .surface_id(target_id)
                       .field_path("targetSurfaceId"));
        const fp::FpScope scope;
        paint_refs refs(&memory);
        select_paints(view, target_id, refs);
        paint_region_set result{std::string(target_id), {}, {}};
        if (!refs.empty()) {
            work charges(limits);
            compile(scope, view, *target, refs, result, charges, memory);
        }
        result.digest = digest(scope, result);
        return result;
    } catch (const unmeasured_work& stopped) {
        auto first = refusal(reason::work_capacity_exceeded);
        first.budget(stopped.budget).limit(stopped.limit);
        auto capacity = first;
        capacity.actual_count(static_cast<std::int64_t>(stopped.limit) + 1);
        return with_capacity(std::move(first), std::move(capacity));
    } catch (refusal_error& error) {
        return memory.refused() ? memory.detail() : std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return memory.refused() ? memory.detail() : refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const precision_error&) {
        auto error = refusal(reason::geometry_not_representable);
        error.surface_id(target_id).operation("paint intersection");
        return error;
    }
}

} // namespace khaoz::worlddata::map
