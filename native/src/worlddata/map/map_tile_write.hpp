#pragma once

#include "map_tile_content.hpp"
#include "normal_form.hpp"

namespace khaoz::worlddata::map {

void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_placement& row,
                        bool display_name = true);
void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_spawn& row);
void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_player_spawn& row);
void write_map_tile_row(form_writer& out, const map_tile_lists& lists, const map_tile_sculpt& row);

} // namespace khaoz::worlddata::map
