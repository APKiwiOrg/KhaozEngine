#pragma once

#include "map_tile_hash.hpp"
#include "map_tile_validation.hpp"
#include "typed_value.hpp"

#include <map>

namespace khaoz::worlddata::map {

class map_tile_buckets {
  public:
    map_tile_buckets(const map_tile_lists& lists, map_tile_grid grid) : grid_(grid) {
        points(lists.placements, &map_tile_selection::placements);
        points(lists.spawns, &map_tile_selection::spawns);
        points(lists.player_spawns, &map_tile_selection::player_spawns);
        for (const auto& row : lists.sculpt)
            tiles[grid_.owner_of_sculpt(row.coord)].sculpt.push_back(&row);
    }

    std::map<map_tile_coord, map_tile_selection> tiles;

  private:
    template <typename Row>
    void points(const map_tile_rows<Row>& rows, map_tile_row_refs<Row> map_tile_selection::* member) {
        if (!rows)
            refuse_unreadable();
        for (const auto& row : *rows) {
            if (!row)
                refuse_unreadable();
            const auto tile = grid_.coord_of(row->x, row->z);
            (tiles[tile].*member).push_back(&row);
        }
    }

    map_tile_grid grid_;
};

} // namespace khaoz::worlddata::map
