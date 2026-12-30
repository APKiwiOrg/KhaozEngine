#include "water_footprint_rows.hpp"

#include <algorithm>
#include <limits>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto min_cell = std::numeric_limits<std::int64_t>::min();
constexpr auto max_cell = std::numeric_limits<std::int64_t>::max();

struct owned_cell {
    lattice_cell position;
    std::size_t owner;
};

struct row_rectangle {
    lattice_rect cells;
    std::size_t owner;
};

bool add(std::int64_t coordinate, std::int64_t offset, std::int64_t& result) {
    if (coordinate > max_cell - offset)
        return false;
    result = coordinate + offset;
    return true;
}

bool slot_corner(patch_key_view key, lattice_cell& corner) {
    const auto x = signed_product(key.slot_x, slot_cells_per_side);
    const auto z = signed_product(key.slot_z, slot_cells_per_side);
    if (!fits_int64(x) || !fits_int64(z))
        return false;
    corner = {low_int64(x), low_int64(z)};
    return true;
}

exact_status world_extent(const ground_frame& frame, lattice_rect cells, membership_rect& extent) {
    exact_xz first, last;
    if (const auto status = frame_world(frame, {cells.min_x, cells.min_z, 1}, first); status != exact_status::ok)
        return status;
    if (const auto status = frame_world(frame, {cells.max_x, cells.max_z, 1}, last); status != exact_status::ok)
        return status;
    extent = {{std::min(first.x, last.x), std::min(first.z, last.z)},
              {std::max(first.x, last.x), std::max(first.z, last.z)}};
    return exact_status::ok;
}

bool add_cells(std::vector<owned_cell>& cells, const space_footprint& footprint, std::size_t rank) {
    lattice_cell corner{};
    if (!slot_corner(footprint.lattice, corner))
        return false;
    for (auto slot : footprint.slot_cells) {
        lattice_cell cell{};
        if (!add(corner.x, slot % slot_cells_per_side, cell.x) || !add(corner.z, slot / slot_cells_per_side, cell.z))
            return false;
        cells.push_back({cell, rank});
    }
    return true;
}

std::vector<owned_cell> order_cells(std::vector<owned_cell> cells) {
    std::ranges::sort(cells, [](const auto& a, const auto& b) {
        return std::tie(a.position.z, a.position.x, a.owner) < std::tie(b.position.z, b.position.x, b.owner);
    });
    const auto tail = std::ranges::unique(cells, [](const auto& a, const auto& b) {
        return a.position.z == b.position.z && a.position.x == b.position.x;
    });
    cells.erase(tail.begin(), tail.end());
    return cells;
}

bool slot_bounds(patch_key_view key, lattice_rect& cells) {
    lattice_cell corner{};
    if (!slot_corner(key, corner))
        return false;
    cells.min_x = corner.x;
    cells.min_z = corner.z;
    return add(corner.x, slot_cells_per_side, cells.max_x) && add(corner.z, slot_cells_per_side, cells.max_z);
}

} // namespace

lattice_result<membership_rect> water_patch_extent(const ground_frame& frame, patch_key_view patch) {
    lattice_rect cells{};
    if (!slot_bounds(patch, cells))
        return exact_status::overflow;
    membership_rect world{};
    if (const auto status = world_extent(frame, cells, world); status != exact_status::ok)
        return status;
    return world;
}

lattice_result<std::vector<water_footprint_rect>>
merge_water_footprint_rows(const ground_frame& frame, std::span<const space_footprint* const> rows) {
    std::vector<water_footprint_rect> output;
    if (rows.empty())
        return output;
    constexpr auto slot_size = slot_cells_per_side * slot_cells_per_side;
    if (rows.size() == 1 && rows.front()->slot_cells.size() == slot_size &&
        rows.front()->lattice.slot_z != min_cell / slot_cells_per_side) {
        lattice_rect cells{};
        if (!slot_bounds(rows.front()->lattice, cells))
            return exact_status::overflow;
        membership_rect world{};
        if (const auto status = world_extent(frame, cells, world); status != exact_status::ok)
            return status;
        output.push_back({rows.front(), frame, cells, world});
        return output;
    }

    std::vector<owned_cell> inputs;
    for (std::size_t rank = 0; rank < rows.size(); ++rank)
        if (!add_cells(inputs, *rows[rank], rank))
            return exact_status::overflow;
    const auto cells = order_cells(std::move(inputs));

    std::vector<row_rectangle> rectangles;
    std::vector<std::size_t> previous, next;
    auto previous_z = min_cell;
    for (std::size_t index = 0; index < cells.size();) {
        const auto z = cells[index].position.z;
        std::int64_t next_z = 0;
        if (!add(z, 1, next_z))
            return exact_status::overflow;
        if (previous_z == min_cell || z != previous_z + 1)
            previous.clear();
        next.clear();
        auto match = previous.begin();
        while (index < cells.size() && cells[index].position.z == z) {
            const auto first = cells[index++];
            const auto start = first.position.x;
            auto end = start;
            while (index < cells.size() && cells[index].position.z == z && end != max_cell &&
                   cells[index].position.x == end + 1) {
                ++index;
                ++end;
            }
            std::int64_t next_x = 0;
            if (!add(end, 1, next_x))
                return exact_status::overflow;
            while (match != previous.end() && rectangles[*match].cells.min_x < start)
                ++match;
            if (match != previous.end() && rectangles[*match].cells.min_x == start &&
                rectangles[*match].cells.max_x == next_x) {
                rectangles[*match].cells.max_z = next_z;
                next.push_back(*match++);
            } else {
                next.push_back(rectangles.size());
                rectangles.push_back({{start, z, next_x, next_z}, first.owner});
            }
        }
        previous.swap(next);
        previous_z = z;
    }

    output.reserve(rectangles.size());
    for (const auto& rectangle : rectangles) {
        membership_rect world{};
        if (const auto status = world_extent(frame, rectangle.cells, world); status != exact_status::ok)
            return status;
        output.push_back({rows[rectangle.owner], frame, rectangle.cells, world});
    }
    return output;
}

} // namespace khaoz::worlddata::map
