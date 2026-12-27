#include "map_tile_validation.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"

#include "common/fp_scope.hpp"

#include <bit>
#include <cmath>
#include <limits>
#include <new>
#include <optional>
#include <set>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::int32_t tile_axis(float position, float tile_size) noexcept {
    const float floored = std::floor(position / tile_size);
    if (std::isnan(floored))
        return 0;
    constexpr auto low = std::numeric_limits<std::int32_t>::min();
    constexpr auto high = std::numeric_limits<std::int32_t>::max();
    if (floored >= static_cast<float>(high))
        return high;
    if (floored <= static_cast<float>(low))
        return low;
    return static_cast<std::int32_t>(floored);
}

map_tile_coord coordinates(float x, float z, float size) noexcept { return {tile_axis(x, size), tile_axis(z, size)}; }

class tile_validator {
  public:
    tile_validator(const map_tile_content& content, map_tile_grid grid, std::string_view source,
                   std::string_view file) noexcept
        : content_(content), grid_(grid), source_(source), file_(file) {}

    map_tile_findings collect() {
        const auto& lists = content_.lists;
        points(lists.placements, map_tile_list::placement, [&](const auto& row, auto& finding) {
            require_text(row.kind, finding);
            if (row.scale <= 0.0F) {
                finding.add(std::isfinite(row.scale) ? map_tile_issue::scale_range : map_tile_issue::scale_nonfinite);
                finding.scale = row.scale;
            }
        });
        points(lists.spawns, map_tile_list::spawn,
               [&](const auto& row, auto& finding) { require_text(row.archetype_id, finding); });
        points(lists.player_spawns, map_tile_list::player_spawn, [](const auto&, auto&) {});
        sculpt();
        if (entries_.empty())
            return {};
        return {content_.coord, source_, file_, std::move(entries_), std::move(ids_), count_};
    }

  private:
    void sculpt() {
        std::set<map_tile_coord> seen;
        const float span = sculpt_tile_side * grid_.sculpt_cell_size;
        const auto& rows = content_.lists.sculpt;
        for (std::size_t i = 0; i < rows.size(); ++i) {
            const auto coord = rows[i].coord;
            map_tile_finding_row finding{
                .sculpt = coord, .index = static_cast<std::int32_t>(i), .list = map_tile_list::sculpt};
            if (!seen.insert(coord).second)
                finding.add(map_tile_issue::duplicate_sculpt);
            check_owner(static_cast<float>(coord.x) * span, static_cast<float>(coord.z) * span, finding);
            retain(finding, std::nullopt);
        }
    }

    template <typename Row, typename Extra>
    void points(const map_tile_rows<Row>& rows, map_tile_list list, Extra extra) {
        if (!rows)
            reject(refusal(reason::schema_malformed));
        std::set<std::string_view> seen;
        for (std::size_t i = 0; i < rows->size(); ++i) {
            const auto& row = (*rows)[i];
            if (!row)
                reject(refusal(reason::schema_malformed));
            const auto id = content_.lists.view(row->id);
            map_tile_finding_row finding{.sculpt = {}, .index = static_cast<std::int32_t>(i), .list = list};
            if (!id || blank(*id))
                finding.add(map_tile_issue::required_id);
            else if (!seen.insert(*id).second)
                finding.add(map_tile_issue::duplicate_id);
            extra(*row, finding);
            check_owner(row->x, row->z, finding);
            retain(finding, id);
        }
    }

    void require_text(map_tile_text text, map_tile_finding_row& finding) const {
        const auto value = content_.lists.view(text);
        if (!value || blank(*value))
            finding.add(map_tile_issue::required_text);
    }

    void check_owner(float x, float z, map_tile_finding_row& finding) const {
        if (coordinates(x, z, grid_.tile_size) != content_.coord) {
            finding.add(map_tile_issue::wrong_owner);
            finding.x = x;
            finding.z = z;
        }
    }

    void retain(map_tile_finding_row finding, std::optional<std::string_view> id) {
        if (finding.issues == 0)
            return;
        if (id) {
            // The extra byte preserves UTF-8 truncation at refusal_text's boundary.
            const auto prefix = id->substr(0, refusal_text::capacity + 1);
            finding.id_start = ids_.size();
            finding.id_size = static_cast<std::uint16_t>(prefix.size());
            ids_.append(prefix);
        }
        finding.first = count_;
        entries_.push_back(finding);
        count_ += static_cast<std::size_t>(std::popcount(finding.issues));
    }

    const map_tile_content& content_;
    map_tile_grid grid_;
    std::string_view source_;
    std::string_view file_;
    std::vector<map_tile_finding_row> entries_;
    std::size_t count_ = 0;
    std::string ids_;
};

} // namespace

map_tile_coord map_tile_grid::coord_of(float x, float z) const noexcept {
    const fp::FpScope scope;
    return coordinates(x, z, tile_size);
}

map_tile_coord map_tile_grid::owner_of_sculpt(map_tile_coord coord) const noexcept {
    const fp::FpScope scope;
    const float span = sculpt_tile_side * sculpt_cell_size;
    return coordinates(static_cast<float>(coord.x) * span, static_cast<float>(coord.z) * span, tile_size);
}

map_tile_validation validate_map_tile(const map_tile_content& content, map_tile_grid grid, std::string_view source,
                                      std::string_view file) noexcept {
    try {
        const fp::FpScope scope;
        return tile_validator(content, grid, source, file).collect();
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
