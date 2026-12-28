#include "world_hash.hpp"

#include "map_tile_validation.hpp"
#include "map_write.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "typed_value.hpp"

#include "../common/sha256.hpp"

#include <map>
#include <new>
#include <optional>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

void append(sha256_stream& hash, std::string_view text) { hash.append(std::as_bytes(std::span(text))); }

class world_hasher {
  public:
    explicit world_hasher(std::string_view manifest) {
        if (manifest.empty())
            refuse_unreadable();
        append(hash_, "kemap/1\n");
        append(hash_, manifest);
        append(hash_, "\n");
    }

    void add(map_tile_coord coord, std::string_view digest) {
        if (previous_ && coord <= *previous_)
            reject(refusal(refusal_reason::order_invalid)
                       .previous_tile_x(previous_->x)
                       .previous_tile_z(previous_->z)
                       .tile_x(coord.x)
                       .tile_z(coord.z));
        previous_ = coord;
        with_signed_decimal(coord.x, [&](auto text) { append(hash_, text); });
        append(hash_, ",");
        with_signed_decimal(coord.z, [&](auto text) { append(hash_, text); });
        append(hash_, "=");
        append(hash_, digest);
        append(hash_, "\n");
    }

    [[nodiscard]] std::string finish() const { return hex_text(hash_.digest()); }

  private:
    sha256_stream hash_;
    std::optional<map_tile_coord> previous_;
};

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

template <typename Visit> void visit_tile_hashes(const map_root& root, const map_tile_lists& lists, Visit visit) {
    map_tile_buckets buckets(lists, {root.tile_size(), root.sculpt_cell_size()});
    for (auto& [coord, selected] : buckets.tiles) {
        auto hashed = hash_map_tile(lists, std::move(selected));
        if (const auto* error = std::get_if<refusal>(&hashed))
            reject(*error);
        visit(coord, std::move(std::get<std::string>(hashed)));
    }
}

world_hash_result hash_world(const map_root& root, root_form form) {
    const auto& digest = root.manifest_digest();
    const auto* manifest = std::get_if<std::string>(&digest);
    if (manifest == nullptr) {
        if (const auto* missing = std::get_if<no_digest>(&digest))
            return *missing;
        return *std::get_if<digest_refusal>(&digest)->detail;
    }
    world_hasher hash(*manifest);
    if (form == root_form::manifest || !root.tiles().empty()) {
        for (const auto& tile : root.tiles())
            hash.add({tile.x, tile.z}, tile.hash);
    } else {
        auto read = read_map_document_lists(root);
        const auto* lists = std::get_if<map_tile_lists>(&read);
        if (lists == nullptr)
            return *std::get_if<refusal>(&read);
        visit_tile_hashes(root, *lists, [&](map_tile_coord coord, std::string_view text) { hash.add(coord, text); });
    }
    return hash.finish();
}

template <typename Result, typename Work> Result guarded_hash(Work work) noexcept {
    try {
        return work();
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace

map_hash_result compose_world_hash(std::string_view manifest, std::span<const root_tile> tiles) noexcept {
    return guarded_hash<map_hash_result>([&] {
        world_hasher hash(manifest);
        for (const auto& tile : tiles)
            hash.add({tile.x, tile.z}, tile.hash);
        return hash.finish();
    });
}

world_hash_result hash_map_world(const map_root& root, root_form form) noexcept {
    return guarded_hash<world_hash_result>([&] { return hash_world(root, form); });
}

map_tile_hashes_result hash_document_tiles(const map_root& root, const map_tile_lists& lists) noexcept {
    return guarded_hash<map_tile_hashes_result>([&]() -> map_tile_hashes_result {
        std::vector<root_tile> result;
        visit_tile_hashes(root, lists, [&](map_tile_coord coord, std::string digest) {
            result.push_back({coord.x, coord.z, std::move(digest)});
        });
        return result;
    });
}

} // namespace khaoz::worlddata::map
