#pragma once

#include "ground_lattice.hpp"
#include "water_work.hpp"

#include <array>
#include <cstdint>

namespace khaoz::worlddata::map {

struct water_bound_chunk {
    lattice_rect bounds;
    std::int64_t faces;
};

[[nodiscard]] water_bound_traversal water_bound_candidates(lattice_rect range) noexcept;

/// Visits the released row/runs within a single patch. A negative count is the terminal single-cell refusal.
template <typename Faces, typename Visit>
void water_bound_chunks(lattice_rect range, std::int64_t limit, Faces faces, Visit visit) {
    const auto width = range.max_x - range.min_x;
    auto start = range.min_z;
    std::int64_t cells = 0;
    std::int64_t total = 0;
    std::array<std::int64_t, slot_cells_per_side> row;
    for (auto z = range.min_z; z < range.max_z; ++z) {
        std::int64_t row_faces = 0;
        for (auto x = range.min_x; x < range.max_x; ++x) {
            auto& count = row[static_cast<std::size_t>(x - range.min_x)];
            count = faces(lattice_cell{x, z});
            row_faces += count;
        }

        if (width <= limit && row_faces <= limit) {
            if (cells + width > limit || total + row_faces > limit) {
                if (cells != 0 && !visit(water_bound_chunk{{range.min_x, start, range.max_x, z}, total}))
                    return;
                start = z;
                cells = total = 0;
            }
            cells += width;
            total += row_faces;
            continue;
        }

        if (cells != 0 && !visit(water_bound_chunk{{range.min_x, start, range.max_x, z}, total}))
            return;
        cells = total = 0;
        start = z + 1;

        auto run_start = range.min_x;
        std::int64_t run_faces = 0;
        for (auto x = range.min_x; x < range.max_x; ++x) {
            const auto count = row[static_cast<std::size_t>(x - range.min_x)];
            if (count > limit) {
                visit(water_bound_chunk{{x, z, x + 1, z + 1}, -count});
                return;
            }
            if (x > run_start && (x - run_start + 1 > limit || run_faces + count > limit)) {
                if (!visit(water_bound_chunk{{run_start, z, x, z + 1}, run_faces}))
                    return;
                run_start = x;
                run_faces = 0;
            }
            run_faces += count;
        }
        if (!visit(water_bound_chunk{{run_start, z, range.max_x, z + 1}, run_faces}))
            return;
    }
    if (cells != 0)
        visit(water_bound_chunk{{range.min_x, start, range.max_x, range.max_z}, total});
}

} // namespace khaoz::worlddata::map
