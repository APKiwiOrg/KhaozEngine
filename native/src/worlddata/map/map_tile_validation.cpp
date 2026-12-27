#include "map_tile_validation.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <limits>
#include <new>
#include <optional>
#include <set>
#include <stdexcept>
#include <string>
#include <utility>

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

map_tile_coord coordinates(float x, float z, float size) noexcept {
    return {tile_axis(x, size), tile_axis(z, size)};
}

class tile_validator {
  public:
    tile_validator(const map_tile_content& content, map_tile_grid grid, std::string_view source,
                   std::string_view file) noexcept : content_(content), grid_(grid), source_(source), file_(file) {}

    map_tile_findings collect() const {
        map_tile_findings findings;
        const auto& lists = content_.lists;
        points(lists.placements, "placements", "placement", findings,
               [&](const map_tile_placement& p, const refusal& base) {
                   require_text(p.kind, base, "kind", findings);
                   if (p.scale <= 0.0F) {
                       const bool finite = std::isfinite(p.scale);
                       auto item = field(base, finite ? reason::value_outside_range : reason::value_nonfinite, "scale");
                       item.minimum_number(0);
                       if (finite)
                           item.actual_number(p.scale);
                       findings.push_back(item);
                   }
               });
        points(lists.spawns, "spawns", "spawn", findings, [&](const map_tile_spawn& s, const refusal& base) {
            require_text(s.archetype_id, base, "archetypeId", findings);
        });
        points(lists.player_spawns, "playerSpawns", "player spawn", findings,
               [](const map_tile_player_spawn&, const refusal&) {});
        sculpt(findings);
        return findings;
    }

  private:
    void sculpt(map_tile_findings& findings) const {
        std::set<map_tile_coord> seen;
        const float span = sculpt_tile_side * grid_.sculpt_cell_size;
        const auto& rows = content_.lists.sculpt;
        for (std::size_t i = 0; i < rows.size(); ++i) {
            const auto coord = rows[i].coord;
            auto base = item("sculpt", "sculpt tile", i);
            base.sculpt_tile_x(coord.x).sculpt_tile_z(coord.z);
            if (base.reason == reason::out_of_memory)
                reject(base);
            if (!seen.insert(coord).second) {
                base.reason = reason::identity_duplicate;
                findings.push_back(base);
            }
            const float x = static_cast<float>(coord.x) * span;
            const float z = static_cast<float>(coord.z) * span;
            check_owner(x, z, base, findings);
        }
    }

    template <typename Row, typename Extra>
    void points(const map_tile_rows<Row>& rows, std::string_view collection, std::string_view kind,
                map_tile_findings& findings, Extra extra) const {
        if (!rows)
            reject(refusal(reason::schema_malformed));
        std::set<std::string_view> seen;
        for (std::size_t i = 0; i < rows->size(); ++i) {
            const auto& row = (*rows)[i];
            if (!row)
                reject(refusal(reason::schema_malformed));
            const auto id = content_.lists.view(row->id);
            auto base = item(collection, kind, i);
            if (id) {
                base.entity_id(*id);
                if (kind == "placement")
                    base.placement_id(*id);
            }
            if (base.reason == reason::out_of_memory)
                reject(base);
            if (!id || blank(*id))
                findings.push_back(field(base, reason::schema_value_required, "id"));
            else if (!seen.insert(*id).second)
                findings.push_back(field(base, reason::identity_duplicate, "id"));
            extra(*row, base);
            check_owner(row->x, row->z, base, findings);
        }
    }

    void require_text(map_tile_text text, const refusal& base, std::string_view name,
                      map_tile_findings& findings) const {
        const auto value = content_.lists.view(text);
        if (!value || blank(*value))
            findings.push_back(field(base, reason::schema_value_required, name));
    }

    void check_owner(float x, float z, const refusal& base, map_tile_findings& findings) const {
        if (coordinates(x, z, grid_.tile_size) != content_.coord) {
            refusal item = base;
            if (item.reason != reason::out_of_memory)
                item.reason = reason::document_tile_ownership_mismatch;
            item.position_x(x).position_z(z);
            findings.push_back(std::move(item));
        }
    }

    [[nodiscard]] static refusal field(refusal base, reason code, std::string_view name) {
        if (base.reason == reason::out_of_memory)
            return base;
        std::string path(base.field_path().view());
        path.append(".").append(name);
        base.reason = code;
        return base.field_path(std::string_view(path));
    }

    [[nodiscard]] refusal item(std::string_view collection, std::string_view kind, std::size_t index) const {
        std::string path = "$.";
        path.append(collection).append("[").append(std::to_string(index)).append("]");
        return refusal(reason::schema_value_required)
            .field_path(std::string_view(path))
            .index(static_cast<std::int32_t>(index))
            .subject_kind(kind)
            .tile_x(content_.coord.x)
            .tile_z(content_.coord.z)
            .source_name(source_)
            .path(file_);
    }

    const map_tile_content& content_;
    map_tile_grid grid_;
    std::string_view source_;
    std::string_view file_;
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
