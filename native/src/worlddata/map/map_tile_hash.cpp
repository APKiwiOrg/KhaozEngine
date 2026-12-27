#include "map_tile_hash.hpp"

#include "map_text.hpp"
#include "map_tile_write.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "typed_value.hpp"

#include "../tiles/list_sort.hpp"
#include "common/fp_scope.hpp"

#include <new>
#include <span>
#include <stdexcept>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

bool id_before(std::optional<std::string_view> lhs, std::optional<std::string_view> rhs) noexcept {
    return rhs && (!lhs || ordinal_compare(*lhs, *rhs) < 0);
}

template <typename Row> map_tile_row_refs<Row> select_rows(const map_tile_rows<Row>& rows) {
    if (!rows)
        refuse_unreadable();
    map_tile_row_refs<Row> result;
    result.reserve(rows->size());
    for (const auto& row : *rows)
        result.push_back(&row);
    return result;
}

map_tile_selection select_all(const map_tile_lists& lists) {
    map_tile_selection result{
        select_rows(lists.placements), select_rows(lists.spawns), select_rows(lists.player_spawns), {}};
    result.sculpt.reserve(lists.sculpt.size());
    for (const auto& row : lists.sculpt)
        result.sculpt.push_back(&row);
    return result;
}

template <typename Row>
void write_rows(form_writer& out, const map_tile_lists& lists, map_tile_row_refs<Row>& ordered) {
    tiles::sort_as_list(std::span(ordered), [&](const auto* lhs, const auto* rhs) {
        if (!*lhs || !*rhs)
            refuse_unreadable();
        return id_before(lists.view(lhs->value().id), lists.view(rhs->value().id));
    });
    out.array([&] {
        for (const auto* row : ordered) {
            if (*row)
                write_map_tile_row(out, lists, row->value());
            else
                out.null();
        }
    });
}

void write_sculpt(form_writer& out, const map_tile_lists& lists, std::vector<const map_tile_sculpt*>& ordered) {
    tiles::sort_as_list(std::span(ordered), [](const auto* lhs, const auto* rhs) { return lhs->coord < rhs->coord; });
    out.array([&] {
        for (const auto* row : ordered)
            write_map_tile_row(out, lists, *row);
    });
}

map_hash_result tile_hash(const map_tile_lists& lists, map_tile_selection selected) {
    const fp::FpScope scope;
    sha256_stream hash;
    std::string buffer;
    form_writer out(scope, buffer, member_order::written, hash);
    out.object({{"placements", [&] { write_rows(out, lists, selected.placements); }},
                {"spawns", [&] { write_rows(out, lists, selected.spawns); }},
                {"playerSpawns", [&] { write_rows(out, lists, selected.player_spawns); }},
                {"sculpt", [&] { write_sculpt(out, lists, selected.sculpt); }}});
    if (!out.finite())
        return refusal(refusal_reason::schema_malformed);
    out.flush();
    return hex_text(hash.digest());
}

template <typename Select> map_hash_result hash_selected(const map_tile_lists& lists, Select select) noexcept {
    try {
        return tile_hash(lists, select());
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace

map_hash_result hash_map_tile(const map_tile_lists& lists, map_tile_selection selected) noexcept {
    return hash_selected(lists, [&] { return std::move(selected); });
}

map_hash_result hash_map_tile(const map_tile_lists& lists) noexcept {
    return hash_selected(lists, [&] { return select_all(lists); });
}

std::optional<refusal> verify_map_tile_hash(const map_tile_content& tile, std::string_view expected,
                                            std::string_view source, std::string_view path) noexcept {
    const auto hashed = hash_map_tile(tile.lists);
    if (const auto* error = std::get_if<refusal>(&hashed))
        return *error;
    const auto& actual = std::get<std::string>(hashed);
    if (actual == expected)
        return std::nullopt;
    return refusal(refusal_reason::digest_mismatch)
        .source_name(source)
        .path(path)
        .tile_x(tile.coord.x)
        .tile_z(tile.coord.z)
        .digest_kind("tile lists")
        .expected_hash(expected)
        .actual_hash(std::string_view(actual));
}

} // namespace khaoz::worlddata::map
