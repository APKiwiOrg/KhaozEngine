#pragma once

#include "map_random_rows.hpp"

namespace map_random {

struct ground_rectangle {
    int min_x;
    int min_z;
    int max_x;
    int max_z;
};

void cover_exterior(row& document, ground_rectangle bounds);
[[nodiscard]] row ground_strip(const row& sample);

void sculpt_ground(row& document, bool corner);
void add_editable_floor(row& document);
} // namespace map_random
