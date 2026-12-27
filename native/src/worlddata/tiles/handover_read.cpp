#include "handover.hpp"

#include "../json/utf16_text.hpp"
#include "catalog_rows.hpp"
#include "layer_list.hpp"
#include "manifest_rows.hpp"
#include "wire.hpp"

#include <algorithm>
#include <bit>
#include <limits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

static_assert(sizeof(khaoz_tiles_text_view) == 16 && sizeof(khaoz_tiles_plane_blocks) == 48);
static_assert(sizeof(khaoz_tiles_region_blocks) == 56 && offsetof(khaoz_tiles_region_blocks, arrived) == 10 &&
              offsetof(khaoz_tiles_region_blocks, planes) == 16);
static_assert(sizeof(khaoz_tiles_world_header) == 64);
static_assert(sizeof(khaoz_tiles_handover) == 80);

bool valid_text(const khaoz_tiles_text_view& text) noexcept {
    return text.present <= 1 && (text.present || (!text.count && !text.units)) &&
           std::ranges::none_of(text.reserved, [](auto byte) { return byte != 0; }) &&
           valid_span(text.units, text.count);
}

bool valid_header(const khaoz_tiles_world_header* header) noexcept {
    return !header || (valid_span(header, 1) && valid_text(header->id) && valid_text(header->display_name) &&
                       valid_span(header->catalog_paths, header->catalog_path_count) &&
                       std::ranges::all_of(std::span(header->catalog_paths, header->catalog_path_count), valid_text));
}

bool valid_region(const khaoz_tiles_region_blocks& row) noexcept {
    if (row.state > KHAOZ_TILES_REGION_KNOWN || row.cause > KHAOZ_WORLDSTORE_RESIDENCY || row.arrived > 1 ||
        row.reserved || !valid_text(row.hash))
        return false;
    if (row.state == KHAOZ_TILES_REGION_LOADED)
        return !row.hash.present &&
               row.plane_count <= static_cast<std::uint32_t>(std::numeric_limits<std::int32_t>::max()) &&
               valid_span(row.planes, row.plane_count);
    return !row.planes && !row.plane_count && !row.arrived && !row.objects && !row.markers &&
           (row.state == KHAOZ_TILES_REGION_KNOWN || !row.hash.present);
}

nullable_manifest_text take_text(const khaoz_tiles_text_view& text) {
    if (!text.present)
        return std::nullopt;
    if (!text.count)
        return std::string{};
    const std::span units(text.units, text.count);
    std::u16string owned(units.begin(), units.end());
    if (!json::pairs_up(owned))
        return owned;
    std::string bytes;
    bytes.reserve(owned.size());
    json::append_utf8(bytes, owned);
    return bytes;
}

manifest take_header(const khaoz_tiles_world_header& header) {
    manifest value;
    value.format_version = 1;
    value.id = take_text(header.id);
    value.display_name = take_text(header.display_name);
    value.next_object_id = header.next_object_id;
    value.plane_count = header.plane_count;
    value.tile_size = header.tile_size;
    value.plane_height = header.plane_height;
    auto& paths = value.catalog_paths.emplace();
    paths.reserve(header.catalog_path_count);
    for (const auto& path : std::span(header.catalog_paths, header.catalog_path_count))
        paths.push_back(take_text(path));
    return value;
}

template <class Read> khaoz_status read_part(const khaoz_tiles_byte_view* view, const Read& read) {
    if (!view)
        return KHAOZ_OK;
    std::span<const std::uint8_t> bytes;
    if (const auto status = byte_view(view, bytes); status != KHAOZ_OK)
        return status;
    const std::string_view payload =
        bytes.empty()
            ? std::string_view{}
            : std::string_view(static_cast<const char*>(static_cast<const void*>(bytes.data())), bytes.size());
    return read(payload) ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status read_parts(const khaoz_tiles_handover& input, world_changes& changes) {
    if (input.header)
        changes.header = take_header(*input.header);
    if (const auto status = read_part(input.foliage,
                                      [&](auto rows) {
                                          manifest part;
                                          if (!rows.empty() && !decode_manifest_rows(rows, part))
                                              return false;
                                          auto& next = changes.foliage.emplace();
                                          next.foliage_layers = std::move(part.foliage_layers);
                                          next.foliage_action =
                                              next.foliage_layers ? block_action::replace : block_action::clear;
                                          return true;
                                      });
        status != KHAOZ_OK)
        return status;
    if (const auto status = read_part(input.clearance,
                                      [&](auto rows) {
                                          manifest part;
                                          if (!rows.empty() && !decode_manifest_rows(rows, part))
                                              return false;
                                          auto& next = changes.clearance.emplace();
                                          next.clearance = std::move(part.clearance);
                                          next.clearance_action =
                                              next.clearance ? block_action::replace : block_action::clear;
                                          return true;
                                      });
        status != KHAOZ_OK)
        return status;
    if (const auto status = read_part(input.index,
                                      [&](auto rows) {
                                          manifest part;
                                          if (!rows.empty() && !decode_manifest_rows(rows, part))
                                              return false;
                                          changes.index = std::move(part.markers);
                                          return true;
                                      });
        status != KHAOZ_OK)
        return status;
    return read_part(input.catalogs, [&](auto rows) {
        changes.catalog_action = rows.empty() ? block_action::clear : block_action::replace;
        return rows.empty() || decode_catalog_rows(rows, changes.catalogs.emplace());
    });
}

template <class Share>
khaoz_status share_block(khaoz_worldstore_token token, khaoz_tiles_block_kind expected, const Share& share) {
    if (!token)
        return KHAOZ_OK;
    std::shared_ptr<const native_block> block;
    if (const auto status = acquire_block(token, block); status != KHAOZ_OK)
        return status == KHAOZ_ERROR_WRONG_KIND ? KHAOZ_ERROR_INVALID_ARGUMENT : status;
    if (block->kind() != expected)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    share(*block);
    return KHAOZ_OK;
}

template <layer_element T>
khaoz_status share_plane_layer(khaoz_worldstore_token token, std::optional<layer<T>>& values) {
    return share_block(token, block_kind_of<T>, [&](const native_block& block) { values.emplace(block); });
}

khaoz_status share_body(const khaoz_tiles_region_blocks& row, region_block& body) {
    body.coord = {row.rx, row.rz};
    body.planes.reserve(row.plane_count);
    for (const auto& source : std::span(row.planes, row.plane_count)) {
        auto& plane = body.planes.emplace_back();
        const std::span tokens(source.layers);
        khaoz_status status = KHAOZ_OK;
        each_layer([&](layer_row place, auto layer_member) {
            if (status == KHAOZ_OK) {
                const auto index = static_cast<std::size_t>(std::countr_zero(place.bit));
                status = share_plane_layer(tokens[index], plane.*layer_member);
            }
        });
        if (status != KHAOZ_OK)
            return status;
    }
    if (const auto status = share_block(row.objects, KHAOZ_TILES_BLOCK_OBJECTS,
                                        [&](const native_block& block) { body.objects = object_rows(block); });
        status != KHAOZ_OK)
        return status;
    return share_block(row.markers, KHAOZ_TILES_BLOCK_MARKERS,
                       [&](const native_block& block) { body.markers = marker_rows(block); });
}

bool has_whole_layers(const region_block& body) noexcept {
    return std::ranges::all_of(body.planes, [](const region_plane& plane) {
        bool whole = true;
        each_layer([&](layer_row, auto member) {
            const auto& values = plane.*member;
            whole = whole && (!values || values->size() == 4096);
        });
        return whole;
    });
}

khaoz_status wrong_planes(region_coord coord, std::size_t actual, std::int32_t expected, refusal_detail& refusal) {
    refusal.reason = KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH;
    refusal.rx = coord.rx;
    refusal.rz = coord.rz;
    refusal.actual_plane_count = static_cast<std::int32_t>(actual);
    refusal.expected_plane_count = expected;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status check_world(const version& base, const khaoz_tiles_handover& input, const world_changes& changes,
                         refusal_detail& refusal) {
    const auto* geometry = tile_part<manifest>(base, geometry_kind);
    const auto planes = input.header ? input.header->plane_count : geometry->plane_count;
    for (const auto& change : changes.regions) {
        if (change.body) {
            if (!std::cmp_equal(change.body->planes.size(), planes))
                return wrong_planes(change.coord, change.body->planes.size(), planes, refusal);
            if (change.body->planes.empty())
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
    }
    const auto loaded = tile_entries(base, region_kind);
    if (input.header && geometry && planes != geometry->plane_count) {
        for (const auto& entry : loaded) {
            if (changes.changed_regions.contains(entry.key))
                continue;
            const region_coord coord{entry.key.x, entry.key.z};
            const auto* body = find_region(base, coord);
            if (body && !std::cmp_equal(body->planes.size(), planes))
                return wrong_planes(coord, body->planes.size(), planes, refusal);
        }
    }
    auto loaded_count = loaded.size();
    for (const auto& change : changes.regions) {
        const bool was_loaded = find_region(base, change.coord) != nullptr;
        if (change.body && !was_loaded && !change.arrived)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        loaded_count -= was_loaded ? 1U : 0U;
        loaded_count += change.body ? 1U : 0U;
    }
    return loaded_count == input.loaded_count ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace

khaoz_status read_handover(const version& base, const khaoz_tiles_handover& input, world_changes& changes,
                           refusal_detail& refusal) {
    if (input.byte_size != sizeof(input))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (input.abi_version != KHAOZ_NATIVE_ABI_VERSION)
        return KHAOZ_ERROR_UNSUPPORTED;
    if (!valid_header(input.header) || (!input.header && !tile_part<manifest>(base, geometry_kind)) ||
        !valid_span(input.regions, input.region_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::span rows(input.regions, input.region_count);
    if (!std::ranges::all_of(rows, valid_region))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    world_changes staged;
    if (const auto status = read_parts(input, staged); status != KHAOZ_OK)
        return status;
    staged.regions.reserve(rows.size());
    for (const auto& row : rows) {
        auto& change = staged.regions.emplace_back(region_change{{row.rx, row.rz},
                                                                 static_cast<khaoz_tiles_region_state>(row.state),
                                                                 static_cast<change_cause>(row.cause),
                                                                 row.arrived != 0,
                                                                 std::nullopt,
                                                                 std::nullopt});
        if (change.state == KHAOZ_TILES_REGION_LOADED) {
            if (const auto status = share_body(row, change.body.emplace()); status != KHAOZ_OK)
                return status;
        } else if (change.state == KHAOZ_TILES_REGION_KNOWN) {
            change.hash = take_text(row.hash);
        }
    }
    for (const auto& change : staged.regions)
        if (change.body && !has_whole_layers(*change.body))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (const auto& change : staged.regions)
        if (!staged.changed_regions.insert(tile_key(region_kind, change.coord)).second)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_world(base, input, staged, refusal); status != KHAOZ_OK)
        return status;
    changes = std::move(staged);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
