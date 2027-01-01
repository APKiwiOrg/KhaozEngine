#pragma once

#include "canvas_primitive.hpp"

namespace khaoz::render::canvas {

struct frame_cell {
    uint32_t column;
    uint32_t line;
    bool repeat_x;
    bool repeat_y;
};

template <typename Visit> bool visit_frame_cells(uint32_t flags, const Visit& visit) {
    const bool repeat_edges = (flags & KHAOZ_CANVAS_REPEAT_EDGES) != 0;
    const bool repeat_center = (flags & KHAOZ_CANVAS_REPEAT_CENTER) != 0;
    for (uint32_t column = 0; column < 3; ++column)
        for (uint32_t line = 0; line < 3; ++line)
            if (!visit(frame_cell{column, line, column == 1 && (line == 1 ? repeat_center : repeat_edges),
                                  line == 1 && (column == 1 ? repeat_center : repeat_edges)}))
                return false;
    return true;
}

} // namespace khaoz::render::canvas
