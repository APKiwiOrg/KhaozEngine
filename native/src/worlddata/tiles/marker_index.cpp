#include "marker_index.hpp"

#include "tile_math.hpp"

#include <algorithm>
#include <map>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

class name_index {
  public:
    explicit name_index(refusal_detail& error) : error_(error) {}

    /// The last one of a name stays.
    void add(region_coord home, const manifest_marker& marker) {
        if (!marker.name) {
            name_region(error_, home);
            refuse_write(error_, KHAOZ_TILES_WRITE_MARKER_NAME_MISSING);
        }
        auto key = ordinal_key(*marker.name);
        if (!key)
            throw invalid_manifest_row{};
        markers_.insert_or_assign(std::move(*key), &marker);
    }

    [[nodiscard]] std::vector<const manifest_marker*> rows() const {
        std::vector<const manifest_marker*> rows;
        rows.reserve(markers_.size());
        for (const auto& [name, marker] : markers_)
            rows.push_back(marker);
        return rows;
    }

  private:
    refusal_detail& error_;
    std::map<std::u16string, const manifest_marker*> markers_;
};

std::uint32_t membership_of(const admission& state, region_coord region) {
    const auto row = state.regions.find(tile_key(region_kind, region));
    return row == state.regions.end() ? std::uint32_t{KHAOZ_TILES_ABSENT} : row->second.membership;
}

} // namespace

std::vector<const manifest_marker*> index_markers(const version& snapshot,
                                                  const std::vector<std::optional<manifest_marker>>& carried,
                                                  refusal_detail& error) {
    const auto& state = require_covered(snapshot, KHAOZ_TILES_RESIDENTS, error);
    name_index index(error);
    for (std::size_t i = 0; i < carried.size(); ++i) {
        const auto& marker = carried[i];
        if (!marker)
            refuse_write(error, KHAOZ_TILES_WRITE_SLOT_EMPTY, "markers[" + std::to_string(i) + ']');
        const auto home = region_of(marker->x, marker->z);
        if (membership_of(state, home) != KHAOZ_TILES_UNLOADED)
            continue;
        if (!marker->name) {
            name_region(error, home);
            refuse_write(error, KHAOZ_TILES_WRITE_SLOT_EMPTY, "markers[" + std::to_string(i) + "].name");
        }
        index.add(home, *marker);
    }

    std::vector<const region_block*> residents;
    for (const auto& [key, row] : state.regions) {
        if (row.membership != KHAOZ_TILES_RESIDENT)
            continue;
        const region_coord region{key.x, key.z};
        const auto* body = find_region(snapshot, region);
        if (!body || !body->markers_covered) {
            error.admission_reason = KHAOZ_TILES_UNCOVERED_FIELD;
            error.field = "markers";
            name_region(error, region);
            throw write_refused{};
        }
        residents.push_back(body);
    }
    std::ranges::sort(residents, {},
                      [](const region_block* body) { return std::pair(body->coord.rz, body->coord.rx); });
    for (const auto* body : residents)
        for (std::size_t i = 0; i < body->markers.size(); ++i) {
            const auto& marker = body->markers[i];
            if (!marker) {
                name_region(error, body->coord);
                refuse_write(error, KHAOZ_TILES_WRITE_SLOT_EMPTY, "markers[" + std::to_string(i) + ']');
            }
            index.add(body->coord, *marker);
        }
    return index.rows();
}

} // namespace khaoz::worlddata::tiles
