#include "plant_cell_proof.hpp"

#include "ground_lattice.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

using triangle = std::array<exact_point, 3>;

std::optional<plant_exact_rect> unit_cell(row_direction rows, plant_cell_address at) noexcept {
    constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
    constexpr auto minimum = std::numeric_limits<std::int64_t>::min();
    if (at.x == maximum || at.z == maximum || (rows == row_direction::negative_z && at.z == minimum))
        return std::nullopt;
    const auto next_z = at.z + 1;
    const bool negative = rows == row_direction::negative_z;
    plant_exact_rect result;
    exact_value::make(at.x, 1, result.minimum.x);
    exact_value::make(at.x + 1, 1, result.maximum.x);
    exact_value::make(negative ? -next_z : at.z, 1, result.minimum.z);
    exact_value::make(negative ? -at.z : next_z, 1, result.maximum.z);
    return result;
}

std::span<const ground_face> cell_faces(const ground_shape_view& shape, std::uint16_t slot) noexcept {
    const auto& rectangle = shape.rectangle;
    const auto x = slot % slot_cells_per_side - rectangle.min_x;
    const auto z = slot / slot_cells_per_side - rectangle.min_z;
    if (x < 0 || z < 0 || x >= rectangle.width || z >= rectangle.depth)
        return {};
    const auto index = static_cast<std::size_t>(z * rectangle.width + x);
    const auto first = shape.first_face[index];
    return shape.faces.subspan(first, shape.first_face[index + 1] - first);
}

bool acquired(const membership_bound_context& context, patch_key_view key) noexcept {
    const auto* read = context.view().read(key);
    return read != nullptr && read->status == surface_patch_status::present && read->payload != nullptr;
}

const ground_shape_view* physical(const membership_bound_context& context, patch_key_view key,
                                  std::uint16_t slot) noexcept {
    if (!acquired(context, key))
        return nullptr;
    const auto& captured = context.view();
    return context.physical({static_cast<std::size_t>(captured.read(key) - captured.reads.data()), slot});
}

unsigned corner(exact_point point, const plant_exact_rect& area) noexcept {
    if ((point.x != area.minimum.x && point.x != area.maximum.x) ||
        (point.z != area.minimum.z && point.z != area.maximum.z))
        return 0;
    const unsigned index = (point.x == area.maximum.x ? 1U : 0U) + (point.z == area.maximum.z ? 2U : 0U);
    return 1U << index;
}

unsigned mask(const triangle& t, const plant_exact_rect& area) noexcept {
    const auto a = corner(t[0], area), b = corner(t[1], area), c = corner(t[2], area);
    return a == 0 || b == 0 || c == 0 || a == b || a == c || b == c ? 0U : a | b | c;
}

} // namespace

std::optional<plant_cell_heights> plant_proof_heights(const ground_shape_view& shape,
                                                      std::span<const ground_face> faces, const plant_exact_rect& area,
                                                      std::int32_t height_denominator) noexcept {
    if (faces.size() != 2)
        return std::nullopt;
    const auto vertices = [&](const ground_face& face) -> triangle {
        return {shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]};
    };
    const auto first = vertices(faces[0]), second = vertices(faces[1]);
    const auto a = mask(first, area), b = mask(second, area), diagonal = a & b;
    if (a == 0 || b == 0 || (a | b) != 15U || (diagonal != 0b1001U && diagonal != 0b0110U))
        return std::nullopt;
    for (const auto& point : first)
        for (const auto& other : second)
            if (point.x == other.x && point.z == other.z && point.y != other.y)
                return std::nullopt;

    plant_cell_heights range{first[0].y, first[0].y};
    for (const auto* points : {&first, &second})
        for (const auto& point : *points) {
            range.minimum = std::min(range.minimum, point.y);
            range.maximum = std::max(range.maximum, point.y);
        }
    if (range.minimum == range.maximum)
        return range;
    for (const auto* points : {&first, &second})
        for (const auto& point : *points)
            if (height_denominator % point.y.denominator() != 0)
                return std::nullopt;

    constexpr auto minimum = std::numeric_limits<std::int64_t>::min();
    if (area.minimum.x.numerator() == minimum || area.maximum.x.numerator() == minimum ||
        area.minimum.z.numerator() == minimum || area.maximum.z.numerator() == minimum)
        return std::nullopt;

    const auto near_x = std::min(magnitude(area.minimum.x.numerator()), magnitude(area.maximum.x.numerator()));
    const auto near_z = std::min(magnitude(area.minimum.z.numerator()), magnitude(area.maximum.z.numerator()));
    const auto near = std::min(near_x, near_z);
    if (near == 0)
        return std::nullopt;
    const auto fraction_bits = static_cast<unsigned>(std::max(0, 24 - static_cast<int>(std::bit_width(near))));
    const auto denominator = static_cast<std::uint64_t>(height_denominator) << fraction_bits;
    const auto fits = [&](exact_value value) {
        return product(magnitude(value.numerator()), denominator) <=
               product(static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()),
                       static_cast<std::uint64_t>(value.denominator()));
    };
    return fits(range.minimum) && fits(range.maximum) ? std::optional{range} : std::nullopt;
}

namespace {

bool is_floor(const effective_surface& surface) noexcept {
    return surface.ground.role == static_cast<std::uint8_t>(surface_role::support_floor);
}

bool aligned(const effective_surface& surface, const effective_surface& grid) noexcept {
    const auto& source = surface.ground.frame.lattice;
    const auto& expected = grid.ground.frame.lattice;
    return !surface.pose && source.cell_unit_metres.numerator == expected.cell_unit_metres.numerator &&
           source.cell_unit_metres.denominator == expected.cell_unit_metres.denominator && source.rows == expected.rows;
}

} // namespace

std::optional<plant_cell_address> plant_cell_at(row_direction rows, exact_xz point) noexcept {
    if (rows == row_direction::positive_z)
        return plant_cell_address{point.x.floor(), point.z.floor()};
    const auto ceiling = point.z.ceiling();
    if (ceiling == std::numeric_limits<std::int64_t>::min())
        return std::nullopt;
    return plant_cell_address{point.x.floor(), -ceiling};
}

std::optional<plant_cell_proof> plant_cell_proof::create(const fp::FpScope& fp, const membership_cold_view& input,
                                                         const membership_bound_context& context,
                                                         const effective_surface& grid, const foliage::binding& binding,
                                                         plant_exact_rect window) {
    const auto& view = input.indexed();
    const auto unit = grid.ground.frame.lattice.cell_unit_metres;
    const bool by_space = binding.kind == foliage::support_kind::space;
    if (by_space) {
        const auto index = input.spaces().find(binding.id);
        if (index == no_space || std::get<space_record>(input.spaces()[index].record->value).kind == space_kind::room)
            return std::nullopt;
    }
    if (grid.pose || unit.numerator != 1 || unit.denominator != 1 || !input.indoor_surfaces().empty())
        return std::nullopt;
    for (const auto* record : input.ordered())
        if (std::holds_alternative<horizontal_opening>(record->value) ||
            std::holds_alternative<cave_portal>(record->value) ||
            std::holds_alternative<vertical_link>(record->value) ||
            (by_space && std::holds_alternative<surface_seam>(record->value)))
            return std::nullopt;
    if (!view.unavailable.empty())
        return std::nullopt;

    const auto scope = plant_acquired(view.scope);
    if (!scope)
        return std::nullopt;
    plant_cell_proof proof(
        input, context, grid, binding.kind,
        {{std::max(scope->minimum.x, window.minimum.x), std::max(scope->minimum.z, window.minimum.z)},
         {std::min(scope->maximum.x, window.maximum.x), std::min(scope->maximum.z, window.maximum.z)}});
    const float reference = by_space ? binding.reference_y : 0;
    if (exact_value::from_single(reference, proof.reference_) != exact_status::ok)
        return std::nullopt;
    if (by_space) {
        exact_value down, up;
        if (exact_value::from_single(binding.search_below, down) != exact_status::ok ||
            exact_value::from_single(binding.search_above, up) != exact_status::ok ||
            proof.reference_.subtract(down, proof.low_) != exact_status::ok ||
            proof.reference_.add(up, proof.high_) != exact_status::ok)
            return std::nullopt;
    }
    for (const auto* record : input.prisms()) {
        const auto& domain = std::get<prism_domain>(record->value).footprint;
        const ground_frame frame{domain.frame};
        const auto room = plant_pose_bounds(fp, frame, input.prism_pose(record->id)).room(domain);
        if (!room)
            return std::nullopt;
        proof.rooms_.push_back(*room);
    }

    std::vector<const effective_surface*> unaligned;
    for (const auto& surface : view.surfaces) {
        if (!is_floor(surface))
            continue;
        if (aligned(surface, grid))
            proof.floors_.push_back(&surface);
        else
            unaligned.push_back(&surface);
    }
    std::vector<membership_rect> other_reads;
    for (const auto* record : input.footprints()) {
        const auto& footprint = std::get<space_footprint>(record->value);
        const auto* surface = view.surface(footprint.lattice.surface_id);
        if (surface == nullptr)
            return std::nullopt;
        if (aligned(*surface, grid)) {
            proof.footprints_.push_back(&footprint);
            continue;
        }
        const auto pose = pose_for(surface->pose);
        if (!pose)
            return std::nullopt;
        unaligned.push_back(surface);
        if (!footprint.slot_cells.empty()) {
            const auto bounds = plant_pose_bounds(fp, surface->ground.frame, pose_ptr(pose))
                                    .slots(footprint.lattice, footprint.slot_cells);
            if (!bounds)
                return std::nullopt;
            other_reads.push_back(*bounds);
        }
    }
    std::ranges::sort(unaligned, {}, [](const auto* entry) { return entry->ground.id; });
    const auto duplicates = std::ranges::unique(unaligned);
    unaligned.erase(duplicates.begin(), duplicates.end());
    for (const auto* surface : unaligned) {
        const auto pose = pose_for(surface->pose);
        if (!pose)
            return std::nullopt;
        const auto range =
            surface_cell_range(fp, surface->ground.frame, pose_ptr(pose), proof.window_.minimum, proof.window_.maximum);
        const auto* possible = std::get_if<lattice_rect>(&range);
        const plant_pose_bounds geometry(fp, surface->ground.frame, pose_ptr(pose));
        if (possible == nullptr || !geometry.certified(*possible))
            return std::nullopt;
        if (!is_floor(*surface))
            continue;
        const auto first = std::ranges::lower_bound(
            view.reads, surface->ground.id,
            [](std::string_view a, std::string_view b) { return ordinal_compare(a, b) < 0; },
            [](const auto& row) { return row.key.surface_id; });
        for (auto read = first; read != view.reads.end() && read->key.surface_id == surface->ground.id; ++read) {
            const auto* shape = context.physical_patch(static_cast<std::size_t>(&*read - view.reads.data()));
            if (shape == nullptr || shape->faces.empty())
                continue;
            const auto bounds = geometry.physical(*shape);
            if (!bounds)
                return std::nullopt;
            other_reads.push_back(*bounds);
        }
    }
    proof.other_reads_.build(std::move(other_reads));
    return proof;
}

plant_cell_check plant_cell_proof::check(const plant_proof_cell& cell) const noexcept {
    using enum plant_cell_check;
    if (cell.fallback)
        return faces;
    const auto area = unit_cell(grid_->ground.frame.lattice.rows, cell.address);
    if (!area)
        return faces;
    if (area->minimum.x < window_.minimum.x || area->maximum.x > window_.maximum.x ||
        area->minimum.z < window_.minimum.z || area->maximum.z > window_.maximum.z)
        return scope;
    const membership_rect cell_bounds{area->minimum, area->maximum};
    if (std::ranges::any_of(rooms_, [&](const auto& room_bounds) { return room_bounds.touches(cell_bounds); }))
        return room;
    if (other_reads_.touches(cell_bounds))
        return other_lattice;

    const auto by_space = kind_ == foliage::support_kind::space;
    const space_footprint* covering = nullptr;
    for (const auto* candidate : footprints_) {
        if (candidate->lattice.slot_x != cell.patch.slot_x || candidate->lattice.slot_z != cell.patch.slot_z ||
            !std::ranges::binary_search(candidate->slot_cells, static_cast<std::int32_t>(cell.slot)))
            continue;
        if (covering != nullptr ||
            (candidate->lower.kind != bound_kind::support_floor &&
             candidate->lower.kind != bound_kind::legacy_exterior_v1) ||
            candidate->lower.surface_id != grid_->ground.id || candidate->lower.opening ||
            candidate->upper.kind != bound_kind::open_top)
            return footprint;
        covering = candidate;
    }
    if (covering == nullptr && by_space)
        return footprint;

    for (const auto* floor : floors_) {
        if (floor == grid_)
            continue;
        const patch_key_view key{floor->ground.id, cell.patch.slot_x, cell.patch.slot_z};
        if (!acquired(*context_, key))
            continue;
        const auto* other = physical(*context_, key, cell.slot);
        if (other == nullptr || !cell_faces(*other, cell.slot).empty())
            return faces;
    }
    const auto* shape = physical(*context_, cell.patch, cell.slot);
    if (shape == nullptr)
        return faces;
    const auto triangles = cell_faces(*shape, cell.slot);
    const auto height_denominator = grid_->ground.frame.lattice.height_unit_metres.denominator;
    const auto range = plant_proof_heights(*shape, triangles, *area, height_denominator);
    if (!range)
        return faces;
    if (covering != nullptr && range->minimum != range->maximum && reference_ >= range->minimum &&
        reference_ <= range->maximum)
        return height;
    if (by_space && (range->minimum <= low_ || range->maximum >= high_ ||
                     std::ranges::any_of(triangles, [](const ground_face& face) { return face.normal.y <= 0; })))
        return height;
    const auto& limits = input_->source().scope;
    if (!rooms_.empty()) {
        exact_value low, high;
        if ((limits.min_y && exact_value::from_single(*limits.min_y, low) != exact_status::ok) ||
            (limits.max_y && exact_value::from_single(*limits.max_y, high) != exact_status::ok))
            return faces;
        if ((limits.min_y && range->minimum < low) || (limits.max_y && range->maximum > high))
            return scope;
    }
    return constant;
}

} // namespace khaoz::worlddata::map
