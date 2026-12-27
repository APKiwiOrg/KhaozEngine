#pragma once

#include "refusal_error.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

/// Rules that C# applies both when it reads a record and when it writes one.
namespace khaoz::worlddata::map::patch_wire {

inline void check_chain_length(std::size_t count, std::string_view record_id) {
    if (count >= 2 && count <= 4097)
        return;
    reject(refusal(refusal_reason::value_outside_range)
               .record_id(record_id)
               .field_path("vertices")
               .actual_count(static_cast<std::int64_t>(count))
               .minimum_integer(2)
               .maximum_integer(4097));
}

inline void check_slot_cells(std::span<const std::int32_t> cells) {
    if (cells.empty() || cells.size() > 4096)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path("slotCells")
                   .actual_count(static_cast<std::int64_t>(cells.size()))
                   .minimum_integer(1)
                   .maximum_integer(4096));
    std::int32_t previous = -1;
    for (std::size_t index = 0; index < cells.size(); ++index) {
        const auto cell = cells[index];
        const auto outside = cell < 0 || cell >= 4096;
        if (outside || cell <= previous) {
            auto error = refusal(outside ? refusal_reason::value_outside_range : refusal_reason::order_invalid)
                             .field_path("slotCells")
                             .index(static_cast<std::int32_t>(index))
                             .actual_integer(cell);
            if (index != 0)
                error.previous_integer(previous);
            if (outside)
                error.minimum_integer(0).maximum_integer(4095);
            reject(error);
        }
        previous = cell;
    }
}

} // namespace khaoz::worlddata::map::patch_wire
