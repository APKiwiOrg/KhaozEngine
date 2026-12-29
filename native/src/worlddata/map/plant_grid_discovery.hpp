#pragma once

#include "map_text.hpp"
#include "plant_chunk_view.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct plant_found_cell {
    std::int64_t slot_x;
    std::int64_t slot_z;
    std::int64_t x;
    std::int64_t z;
    const surface_patch* patch;
};

/// Acquired patch order, then present cells in row-major order within each patch.
class plant_grid_discovery {
  public:
    [[nodiscard]] static plant_status find(const plant_chunk_view& chunk, std::string_view surface,
                                           const lattice_rect& range, std::vector<plant_found_cell>& out) {
        const auto& view = *chunk.effective;
        const auto reads = std::ranges::equal_range(view.reads, surface, ordinal_less{},
                                                    [](const auto& read) { return read.key.surface_id; });
        const auto first_x = floor_slot(range.min_x), last_x = floor_slot(range.max_x - 1);
        const auto first_z = floor_slot(range.min_z), last_z = floor_slot(range.max_z - 1);
        for (const auto& read : reads) {
            const auto& key = read.key;
            if (key.slot_x < first_x || key.slot_x > last_x || key.slot_z < first_z || key.slot_z > last_z)
                continue;
            if (read.status == surface_patch_status::present || read.status == surface_patch_status::known_empty) {
                if (read.payload != nullptr)
                    append(chunk, range, read.key, *read.payload, out);
                continue;
            }

            // The view can resolve an explicit read as known empty, including in an effective context.
            const auto found = view.patch(read.key);
            if (found.status != surface_patch_status::present && found.status != surface_patch_status::known_empty)
                return plant_status::unavailable;
            if (found.payload != nullptr)
                append(chunk, range, read.key, *found.payload, out);
        }
        return plant_status::complete;
    }

  private:
    static void append(const plant_chunk_view& chunk, const lattice_rect& range, patch_key_view key,
                       const surface_patch& patch, std::vector<plant_found_cell>& out) {
        const auto& data = patch.data();
        const auto& rect = data.rectangle;
        const auto x = key.slot_x * slot_cells_per_side + rect.min_x;
        const auto z = key.slot_z * slot_cells_per_side + rect.min_z;
        const auto left = std::max<std::int64_t>(0, range.min_x - x);
        const auto right = std::min<std::int64_t>(rect.width, range.max_x - x);
        const auto top = std::max<std::int64_t>(0, range.min_z - z);
        const auto bottom = std::min<std::int64_t>(rect.depth, range.max_z - z);
        for (auto row = top; row < bottom; ++row) {
            const auto row_start = row * rect.width;
            const auto stop = row_start + right;
            for (auto start = row_start + left; start < stop;) {
                const auto offset = start % 64, width = std::min(64 - offset, stop - start);
                auto bits = (data.presence[static_cast<std::size_t>(start / 64)] >> static_cast<unsigned>(offset)) &
                            (std::numeric_limits<std::uint64_t>::max() >> static_cast<unsigned>(64 - width));
                while (bits != 0) {
                    const auto col = start - row_start + std::countr_zero(bits);
                    if (chunk.grid_cells_visited != nullptr)
                        ++*chunk.grid_cells_visited;
                    out.push_back({key.slot_x, key.slot_z, x + col, z + row, &patch});
                    bits &= bits - 1;
                }
                start += width;
            }
        }
    }
};

} // namespace khaoz::worlddata::map
