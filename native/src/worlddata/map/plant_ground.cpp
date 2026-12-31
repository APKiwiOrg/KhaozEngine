#include "plant_ground.hpp"

#include "plant_dependencies.hpp"

#include "ground_query.hpp"
#include "map_text.hpp"
#include "plant_grid_discovery.hpp"
#include "plant_ledger.hpp"
#include "plant_raster.hpp"
#include "plant_world_paint.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

float outward(double value, bool lower) noexcept {
    const auto rounded = static_cast<float>(value);
    constexpr auto infinity = std::numeric_limits<float>::infinity();
    if (lower)
        return static_cast<double>(rounded) > value ? std::nextafter(rounded, -infinity) : rounded;
    return static_cast<double>(rounded) < value ? std::nextafter(rounded, infinity) : rounded;
}

bool present(const surface_patch_view& patch, std::int64_t x, std::int64_t z) noexcept {
    if (x < 0 || x >= patch.rectangle.width || z < 0 || z >= patch.rectangle.depth)
        return false;
    const auto index = static_cast<std::size_t>(z * patch.rectangle.width + x);
    return (patch.presence[index / 64] >> (index % 64) & 1U) != 0;
}

} // namespace

struct plant_ground::builder {
    const fp::FpScope& scope;
    const plant_chunk_view& chunk;
    bool sparse_discovery;
    std::int64_t& faces;
    plant_world_paint world_paint;
    /// The faces of logical fallback cells, which no membership context holds.
    std::int64_t fallback_faces = 0;

    /// The unposed paint surfaces that target a floor, lowest precedence first.
    [[nodiscard]] std::vector<const effective_surface*> paint_of(std::string_view floor) const {
        std::vector<const effective_surface*> sources;
        for (const auto& surface : chunk.effective->surfaces)
            if (surface.paint_target == floor &&
                surface.ground.role == static_cast<std::uint8_t>(surface_role::paint_override) && !surface.pose)
                sources.push_back(&surface);
        std::ranges::sort(sources, [](const effective_surface* a, const effective_surface* b) {
            if (a->ground.paint_priority != b->ground.paint_priority)
                return a->ground.paint_priority < b->ground.paint_priority;
            return ordinal_compare(a->ground.id, b->ground.id) > 0;
        });
        return sources;
    }

    [[nodiscard]] plant_status paint(std::span<const effective_surface* const> sources, patch& into) {
        const auto& view = *chunk.effective;
        for (const auto* source : sources) {
            const auto reads = std::ranges::equal_range(view.reads, source->ground.id, ordinal_less{},
                                                        [](const auto& read) { return read.key.surface_id; });
            for (const auto& read : reads) {
                if (read.status != surface_patch_status::present || read.payload == nullptr)
                    continue;
                if (into.paint.empty()) {
                    const auto own = into.shape.data().paint;
                    into.paint.assign(own.begin(), own.end());
                }
                const auto status = world_paint.apply(into.shape.data(), *source, *read.payload, into.paint);
                if (status != plant_status::complete)
                    return status;
            }
        }
        return plant_status::complete;
    }

    /// Present cells in patch order, then z and x within each patch.
    [[nodiscard]] plant_status find(const effective_surface& surface, const lattice_rect& range,
                                    std::vector<plant_found_cell>& out) const {
        const auto& view = *chunk.effective;
        for (auto slot_z = floor_slot(range.min_z); slot_z <= floor_slot(range.max_z - 1); ++slot_z) {
            for (auto slot_x = floor_slot(range.min_x); slot_x <= floor_slot(range.max_x - 1); ++slot_x) {
                const patch_key_view key{surface.ground.id, slot_x, slot_z};
                const auto found = view.patch(key);
                if (found.status != surface_patch_status::present &&
                    found.status != surface_patch_status::known_empty) {
                    if (view.read(key) != nullptr)
                        return plant_status::unavailable;
                    continue;
                }
                if (found.payload == nullptr)
                    continue;
                const auto& data = found.payload->data();
                const auto x = slot_x * slot_cells_per_side, z = slot_z * slot_cells_per_side;
                const auto& rect = data.rectangle;
                const auto min_x = std::max<std::int64_t>(rect.min_x, range.min_x - x);
                const auto min_z = std::max<std::int64_t>(rect.min_z, range.min_z - z);
                const auto max_x = std::min<std::int64_t>(rect.min_x + rect.width, range.max_x - x);
                const auto max_z = std::min<std::int64_t>(rect.min_z + rect.depth, range.max_z - z);
                for (auto row = min_z; row < max_z; ++row)
                    for (auto col = min_x; col < max_x; ++col) {
                        if (chunk.grid_discovery_steps != nullptr)
                            ++*chunk.grid_discovery_steps;
                        if (present(data, col - rect.min_x, row - rect.min_z))
                            out.push_back({slot_x, slot_z, x + col, z + row, found.payload});
                    }
            }
        }
        return plant_status::complete;
    }

    [[nodiscard]] plant_status fill(grid& into, plant_lattice& lattice,
                                    std::span<const effective_surface* const> paints,
                                    std::span<const plant_found_cell> cells) {
        const auto& surface = *into.surface;
        const auto validated = validate_ground(surface.ground, *cells.front().patch);
        if (const auto* error = std::get_if<refusal>(&validated))
            return plant_status_of(*error);
        const auto& ground = *std::get_if<validated_ground>(&validated);
        cell_mask mask;
        for (const auto& at : cells)
            static_cast<void>(mask.add(slot_cell(at.x, at.z)));
        const auto count = count_faces(ground, mask, true);
        if (faces + count > chunk.limits.faces)
            return plant_status::capacity_exceeded;
        faces += count;
        const auto fallback = count - count_faces(ground, mask, false);
        fallback_faces += fallback;
        // The managed compile reserves four full parents for a cell of the old tile recipe.
        const auto reserved = 4 * max_parent_children * list_fallback_cells(ground, mask, {});
        if (chunk.ledger != nullptr && !chunk.ledger->settle(static_cast<std::int64_t>(reserved) - fallback))
            return plant_status::capacity_exceeded;
        auto compiled = compile_ground(ground, {mask, static_cast<std::uint32_t>(count), true});
        if (const auto* error = std::get_if<refusal>(&compiled))
            return plant_status_of(*error);
        const auto number = static_cast<std::uint32_t>(into.patches.size());
        auto& compiled_patch = into.patches.emplace_back(patch{
            std::move(*std::get_if<ground_shape>(&compiled)), {}, {}, plant_slot_index(mask.rows, into.rows.size())});
        if (const auto status = paint(paints, compiled_patch); status != plant_status::complete)
            return status;
        auto placed = transform_patch(scope, compiled_patch.shape.data(), into.coordinates.pose());
        if (const auto* error = std::get_if<refusal>(&placed))
            return plant_status_of(*error);
        auto* world = std::get_if<std::optional<posed_patch>>(&placed);
        if (world == nullptr)
            return plant_status::not_representable;
        if (*world)
            compiled_patch.placed.emplace(std::move(**world));

        const auto& data = cells.front().patch->data();
        constexpr std::size_t vertex_side = slot_cells_per_side + 1;
        std::array<std::uint64_t, (vertex_side * vertex_side + 63) / 64> vertices{};
        for (const auto& at : cells) {
            const auto slot = static_cast<std::size_t>(slot_cell(at.x, at.z));
            const auto first = (slot / slot_cells_per_side) * vertex_side + slot % slot_cells_per_side;
            for (const auto corner : {first, first + 1, first + vertex_side, first + vertex_side + 1})
                vertices[corner / 64] |= std::uint64_t{1} << (corner % 64);
        }
        lattice.prepare_patch(vertices,
                              {cells.front().slot_x * slot_cells_per_side, cells.front().slot_z * slot_cells_per_side});
        for (const auto& at : cells) {
            const auto x = static_cast<std::int32_t>(at.x - at.slot_x * slot_cells_per_side - data.rectangle.min_x);
            const auto z = static_cast<std::int32_t>(at.z - at.slot_z * slot_cells_per_side - data.rectangle.min_z);
            const auto& authored =
                data.cells[static_cast<std::size_t>(z) * static_cast<std::size_t>(data.rectangle.width) +
                           static_cast<std::size_t>(x)];
            const auto heights = heights_of(data, x, z);
            const auto sw = plant_metres(surface.ground.frame, heights.sw),
                       se = plant_metres(surface.ground.frame, heights.se),
                       nw = plant_metres(surface.ground.frame, heights.nw),
                       ne = plant_metres(surface.ground.frame, heights.ne);
            if (!sw || !se || !nw || !ne)
                return plant_status::not_representable;
            const auto sw_normal = lattice.normal(scope, at.x, at.z);
            if (!sw_normal)
                return lattice.error();
            const auto se_normal = lattice.normal(scope, at.x + 1, at.z);
            if (!se_normal)
                return lattice.error();
            const auto nw_normal = lattice.normal(scope, at.x, at.z + 1);
            if (!nw_normal)
                return lattice.error();
            const auto ne_normal = lattice.normal(scope, at.x + 1, at.z + 1);
            if (!ne_normal)
                return lattice.error();
            const auto split = split_sw_ne(heights, {authored.cut, authored.rotation, authored.topology});
            if (const auto* error = std::get_if<refusal>(&split))
                return plant_status_of(*error);
            into.rows.push_back({{*sw, *se, *nw, *ne, *sw_normal, *se_normal, *nw_normal, *ne_normal},
                                 authored,
                                 number,
                                 static_cast<std::uint16_t>(slot_cell(at.x, at.z)),
                                 *std::get_if<bool>(&split),
                                 ground.fallback(authored)});
        }
        return plant_status::complete;
    }

    [[nodiscard]] plant_status build(const effective_surface& surface, exact_xz minimum, exact_xz maximum, grid& into) {
        const auto& frame = surface.ground.frame;
        const auto unit = frame.lattice.cell_unit_metres;
        exact_value size;
        if (exact_value::make(unit.numerator, unit.denominator, size) != exact_status::ok)
            return plant_status::not_representable;
        const plant_grid_coordinates coordinates(scope, surface, size.to_single());
        const auto range = surface_cell_range(scope, frame, coordinates.pose(), minimum, maximum);
        if (const auto* error = std::get_if<refusal>(&range))
            return plant_status_of(*error);
        const auto* cells_at = std::get_if<lattice_rect>(&range);
        if (cells_at == nullptr)
            return plant_status::not_representable;
        auto cells = *cells_at;
        constexpr auto low = std::numeric_limits<std::int64_t>::min(), high = std::numeric_limits<std::int64_t>::max();
        if (cells.min_x <= low + 1 || cells.min_z <= low + 1 || cells.max_x >= high - 1 || cells.max_z >= high - 1)
            return plant_status::not_representable;
        // One cell of margin absorbs the float floor at the edges of the rectangle.
        cells = {cells.min_x - 1, cells.min_z - 1, cells.max_x + 1, cells.max_z + 1};
        const auto area = (static_cast<double>(cells.max_x) - static_cast<double>(cells.min_x)) *
                          (static_cast<double>(cells.max_z) - static_cast<double>(cells.min_z));
        if (area > 4.0 * static_cast<double>(chunk.limits.faces) + 64.0)
            return plant_status::capacity_exceeded;
        into = {&surface, coordinates, cells, {}, {}, {}};
        plant_lattice lattice(*chunk.effective, surface, chunk.layer->sampling.normal_boundary_height);
        if (lattice.error() != plant_status::complete)
            return lattice.error();

        std::vector<plant_found_cell> found;
        const auto discovery = sparse_discovery ? plant_grid_discovery::find(chunk, surface.ground.id, cells, found)
                                                : find(surface, cells, found);
        if (discovery != plant_status::complete)
            return discovery;
        const auto paints = paint_of(surface.ground.id);
        for (std::size_t first = 0; first < found.size();) {
            auto last = first + 1;
            while (last < found.size() && found[last].slot_x == found[first].slot_x &&
                   found[last].slot_z == found[first].slot_z)
                ++last;
            const auto status = fill(into, lattice, paints, std::span(found).subspan(first, last - first));
            if (status != plant_status::complete)
                return status;
            first = last;
        }
        if (chunk.dependencies != nullptr)
            for (const auto& [slot, payload] : lattice.slots()) {
                const patch_key_view key{surface.ground.id, slot.first, slot.second};
                const auto* read = chunk.effective->read(key);
                chunk.dependencies->add("normal-slot", plant_patch_part(key),
                                        payload != nullptr && read != nullptr ? read->digest : "absent");
            }
        return plant_status::complete;
    }
};

std::optional<std::size_t> plant_ground::grid::find(std::int64_t column, std::int64_t row) const noexcept {
    if (column < cells.min_x || column >= cells.max_x || row < cells.min_z || row >= cells.max_z)
        return std::nullopt;
    const auto slot = std::pair{floor_slot(row), floor_slot(column)};
    const auto coords = [](const patch& part) {
        const auto key = part.shape.data().key;
        return std::pair{key.slot_z, key.slot_x};
    };
    const auto found = patches.size() == 1 ? patches.begin() : std::ranges::lower_bound(patches, slot, {}, coords);
    if (found == patches.end() || coords(*found) != slot)
        return std::nullopt;
    return found->cells.find(static_cast<std::size_t>(slot_cell(column, row)));
}

plant_cell_probe plant_ground::grid::probe(exact_xz point) const noexcept {
    if (!proved)
        return {};
    const auto address = plant_cell_at(surface->ground.frame.lattice.rows, point);
    if (!address)
        return {};
    const auto place = find(address->x, address->z);
    if (!place)
        return {};
    const auto& row = rows[*place];
    const auto key = patches[row.patch].shape.data().key;
    return proved->read(*place, {*address, key, row.slot_cell, row.fallback});
}

plant_surface_point plant_refused(plant_failure failure) noexcept {
    plant_surface_point point;
    point.status = failure.status;
    point.refusal = failure.refusal;
    point.reason = plant_reason::refused;
    return point;
}

std::variant<plant_ground, plant_failure> plant_ground::prepare(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                                                bool cache_cells, plant_work* work) noexcept {
    plant_work unused;
    auto& meter = work != nullptr ? *work : unused;
    const auto& view = *chunk.effective;
    const auto& layer = *chunk.layer;
    if (chunk.kernel == nullptr && chunk.densities.size() != layer.chunks.size())
        return plant_status::invalid;
    if (chunk.limits.prepare_scopes < 1)
        return plant_status::capacity_exceeded;
    if (chunk.kernel == nullptr)
        ++meter.prepare_scopes;
    switch (view.status) {
    case space_acquire_status::incomplete:
        return plant_status::unavailable;
    case space_acquire_status::capacity_exceeded:
        return plant_status::capacity_exceeded;
    case space_acquire_status::not_representable:
        return plant_status::not_representable;
    case space_acquire_status::complete:
        break;
    }
    const bool named = layer.support.kind == foliage::support_kind::surface;
    if (named && std::ranges::find(chunk.declared_floors, layer.support.id) == chunk.declared_floors.end())
        return plant_status::missing_support;

    try {
        std::vector<const effective_surface*> floors;
        for (const auto& surface : view.surfaces)
            if (surface.ground.role == static_cast<std::uint8_t>(surface_role::support_floor) &&
                (!named || surface.ground.id == layer.support.id))
                floors.push_back(&surface);
        std::ranges::sort(floors, ordinal_less{}, [](const auto* floor) { return floor->ground.id; });

        plant_read_reach padding;
        for (const auto* floor : floors)
            if (!padding.include(scope, *floor))
                return plant_status::not_representable;
        const auto reach = padding.distance(layer.edge_fade);

        const auto rectangle = plant_chunk_rectangle(scope, chunk);
        if (!rectangle)
            return plant_status::not_representable;
        plant_exact_rect wanted;
        if (exact_value::from_single(outward(rectangle->min_x - reach, true), wanted.minimum.x) != exact_status::ok ||
            exact_value::from_single(outward(rectangle->min_z - reach, true), wanted.minimum.z) != exact_status::ok ||
            exact_value::from_single(outward(rectangle->max_x + reach, false), wanted.maximum.x) != exact_status::ok ||
            exact_value::from_single(outward(rectangle->max_z + reach, false), wanted.maximum.z) != exact_status::ok)
            return plant_status::not_representable;
        if (reach > 0) {
            const auto acquired = plant_acquired(view.scope);
            if (!acquired)
                return plant_status::not_representable;
            if (wanted.minimum.x < acquired->minimum.x || wanted.minimum.z < acquired->minimum.z ||
                wanted.maximum.x > acquired->maximum.x || wanted.maximum.z > acquired->maximum.z)
                return plant_status::unavailable;
            if (chunk.dependencies != nullptr)
                chunk.dependencies->add("context-reach", std::bit_cast<std::int64_t>(reach));
        }

        std::vector<grid> grids;
        std::int64_t fallback_faces;
        {
            builder build{scope, chunk, cache_cells, meter.faces, {chunk.admission, true, nullptr}};
            grids.reserve(floors.size());
            for (const auto* floor : floors) {
                auto& into = grids.emplace_back();
                const auto status = build.build(*floor, wanted.minimum, wanted.maximum, into);
                if (status != plant_status::complete)
                    return status;
            }
            fallback_faces = build.fallback_faces;
        }
        struct face_progress {
            const std::vector<grid>& grids;
            plant_face_count compiled;
        } progress_work{grids, {meter.faces, chunk.ledger}};
        const membership_context_progress progress{
            &progress_work,
            [](void* state, const validated_ground& ground, const cell_mask& requested) {
                auto& counted = *static_cast<face_progress*>(state);
                const auto key = ground.patch().key;
                const auto floor = std::ranges::lower_bound(counted.grids, key.surface_id, ordinal_less{},
                                                            [](const grid& row) { return row.surface->ground.id; });
                auto extra = requested;
                if (floor != counted.grids.end() && floor->surface->ground.id == key.surface_id) {
                    const auto compiled = std::ranges::lower_bound(
                        floor->patches, key, [](const auto& a, const auto& b) { return key_compare(a, b) < 0; },
                        [](const patch& row) { return row.shape.data().key; });
                    if (compiled != floor->patches.end() && compiled->shape.data().key == key) {
                        for (std::size_t row = 0; row < extra.rows.size(); ++row) {
                            auto slots = extra.rows[row];
                            while (slots != 0) {
                                const auto column = static_cast<std::size_t>(std::countr_zero(slots));
                                slots &= slots - 1;
                                if (compiled->cells.find(row * slot_cells_per_side + column))
                                    extra.rows[row] &= ~(std::uint64_t{1} << column);
                            }
                        }
                    }
                }
                counted.compiled.add(count_faces(ground, extra));
            },
            [](void* state, std::size_t faces) {
                static_cast<const face_progress*>(state)->compiled.add(static_cast<std::int64_t>(faces));
            }};
        // Only fallback faces can pass the allowance here, and the grids never pass it themselves.
        auto space = plant_space::prepare(scope, chunk, wanted.minimum, wanted.maximum,
                                          static_cast<std::size_t>(chunk.limits.faces - fallback_faces), progress);
        if (chunk.ledger != nullptr && !chunk.ledger->settle())
            return plant_status::capacity_exceeded;
        if (const auto* status = std::get_if<plant_failure>(&space))
            return *status;
        auto ready = std::move(*std::get_if<plant_space>(&space));
        meter.faces = fallback_faces + static_cast<std::int64_t>(ready.face_count());
        plant_materials materials(chunk);
        if (cache_cells && grids.size() == 1 && !grids.front().rows.empty()) {
            auto& only = grids.front();
            try {
                if (auto proof = ready.cell_proof(scope, *only.surface, layer.support, wanted))
                    only.proved.emplace(std::move(*proof), only.rows.size());
            } catch (const std::bad_alloc&) {
                only.proved.reset();
            } catch (const std::length_error&) {
                only.proved.reset();
            }
        }
        return plant_ground(chunk, std::move(grids), std::move(ready), std::move(materials));
    } catch (const std::bad_alloc&) {
        return plant_allocation_failure();
    } catch (const std::length_error&) {
        return plant_status::capacity_exceeded;
    } catch (const refusal_error& error) {
        if (chunk.ledger != nullptr)
            chunk.ledger->refuse(error.detail);
        return plant_failure{plant_status::capacity_exceeded, error.detail.reason};
    }
}

plant_surface_point plant_ground::sample(const fp::FpScope& scope, float x, float z,
                                         plant_worker& worker) const noexcept try {
    const auto density = plant_raster_density(scope, *chunk_, x, z);
    if (!density)
        return plant_refused(plant_status::unavailable);
    return decide(scope, {x, z}, *density, worker);
} catch (const std::bad_alloc&) {
    return plant_refused(plant_allocation_failure());
} catch (const std::length_error&) {
    return plant_refused(plant_status::capacity_exceeded);
}

plant_surface_point plant_ground::decide(const fp::FpScope& scope, float_xz world, float density,
                                         plant_worker& worker) const {
    const auto [x, z] = world;
    exact_xz point;
    if (exact_value::from_single(x, point.x) != exact_status::ok ||
        exact_value::from_single(z, point.z) != exact_status::ok)
        return plant_refused(plant_status::not_representable);

    const grid* chosen_grid = nullptr;
    const cell* chosen = nullptr;
    float fx = 0, fz = 0;
    std::optional<std::string_view> owner, occupied;
    const bool named = chunk_->layer->support.kind == foliage::support_kind::surface;
    const auto take = [&](const grid& of, std::int64_t column, std::int64_t row) {
        const auto place = of.find(column, row);
        if (!place)
            return false;
        chosen_grid = &of;
        chosen = &of.rows[*place];
        // The fractions inside the chosen cell, even when the point itself rounds out of it.
        const auto at = of.coordinates.locate(world);
        fx = at.tx - static_cast<float>(column);
        fz = at.tz - static_cast<float>(row);
        return true;
    };
    if (named) {
        for (const auto& candidate : grids_) {
            const auto at = candidate.coordinates.locate(world);
            if (take(candidate, at.column, at.row))
                owner = candidate.surface->ground.id;
        }
    } else {
        const auto choice =
            space_.bound(scope, point, worker, grids_.size() == 1 ? grids_.front().probe(point) : plant_cell_probe{});
        if (choice.status != plant_status::complete)
            return plant_refused(choice.status);
        if (choice.patch) {
            const auto found = std::ranges::find_if(
                grids_, [&](const auto& row) { return row.surface->ground.id == choice.patch->surface_id; });
            const auto column = choice.patch->slot_x * slot_cells_per_side + choice.slot_cell % slot_cells_per_side;
            const auto row = choice.patch->slot_z * slot_cells_per_side + choice.slot_cell / slot_cells_per_side;
            if (found == grids_.end() || !take(*found, column, row))
                return plant_refused(plant_status::unavailable);
            owner = choice.owner;
            occupied = choice.space;
        }
    }
    plant_surface_point result;
    if (chosen == nullptr) {
        if (named)
            result.owner = chunk_->layer->support.id;
        return result;
    }

    const auto ground = plant_ground_at(scope, chosen->corners, chosen->data, chosen->split, fx, fz);
    if (!ground)
        return plant_refused(plant_status::not_representable);
    const auto& patch = chosen_grid->patches[chosen->patch];
    const auto& shape = patch.world();
    const auto answer = ground_parent_face(shape, {chosen->slot_cell, ground->parent}, point);
    if (answer.status != answer_status::hit)
        return plant_refused(plant_status::not_representable);
    const auto& face = shape.faces[answer.face];
    const plant_face key{shape.key, chosen->slot_cell, ground->parent, face.child};
    const auto& painted = patch.paint.empty() ? shape.paint[answer.face] : patch.paint[answer.face];
    const auto coverage = materials_.coverage(scope, key, painted, point, worker.material_work);
    result.reason = materials_.reason(coverage, chosen->data.flags, result.material, worker.material_work);
    if (density <= 0.0F)
        result.reason = plant_reason::raster_zero;
    float height = ground->height;
    auto normal = ground->normal;
    if (const auto* pose = chosen_grid->coordinates.pose()) {
        exact_value local;
        if (exact_value::from_single(height, local) != exact_status::ok)
            return plant_refused(plant_status::not_representable);
        const auto placed_height = pose->height(scope, local);
        const auto placed_normal = pose->normal(scope, normal);
        const auto* raised = std::get_if<exact_value>(&placed_height);
        const auto* turned = std::get_if<float3>(&placed_normal);
        for (const auto* failure : {std::get_if<refusal>(&placed_height), std::get_if<refusal>(&placed_normal)})
            if (failure != nullptr)
                return plant_refused(plant_point_transform_status(*failure));
        if (raised == nullptr || turned == nullptr)
            return plant_refused(plant_status::not_representable);
        height = raised->to_single();
        normal = *turned;
    }
    if (named) {
        const auto seen = space_.occupied(scope, point, height, worker, chosen_grid->probe(point));
        if (seen.status != plant_status::complete)
            return plant_refused(seen.status);
        occupied = seen.space;
    }
    result.owner = owner;
    result.space = occupied;
    result.face = key;
    result.height = height;
    result.normal = normal;
    result.density = result.reason == plant_reason::accepted ? std::clamp(density, 0.0F, 1.0F) : 0.0F;
    return result;
}

} // namespace khaoz::worlddata::map
