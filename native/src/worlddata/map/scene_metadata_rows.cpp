#include "scene_metadata.hpp"

#include "answer_errors.hpp"
#include "map_write.hpp"

#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using status = scene_metadata_status;
using reason = refusal_reason;

scene_metadata_failure failed_read(surface_patch_status reason_status, std::optional<refusal> detail = {}) noexcept {
    if (detail && detail->reason == reason::out_of_memory)
        return {status::out_of_memory, std::move(detail)};
    if (reason_status == surface_patch_status::missing)
        return {status::missing, std::move(detail)};
    if (reason_status == surface_patch_status::unloaded)
        return {status::incomplete, std::move(detail)};
    return {status::corrupt, std::move(detail)};
}

template <typename Result, typename Read> Result guarded_metadata(Read read) noexcept {
    try {
        return read();
    } catch (const limit_reached& error) {
        if (error.detail.reason == reason::out_of_memory)
            return scene_metadata_failure{status::out_of_memory, error.detail};
        return scene_metadata_failure{status::capacity_exceeded, error.detail};
    } catch (const std::bad_alloc&) {
        return scene_metadata_failure{status::out_of_memory, refusal(reason::out_of_memory)};
    } catch (const std::length_error&) {
        return scene_metadata_failure{status::out_of_memory, refusal(reason::out_of_memory)};
    }
}

std::optional<scene_metadata_failure> charge_page(const generation_files& files, bool stored, surface_file_kind kind,
                                                  std::string_view digest, scene_scan& scan) {
    if (!stored)
        return {};
    const auto sized = files.page_bytes(kind, digest);
    if (const auto* error = std::get_if<surface_storage_failure>(&sized))
        return failed_read(error->status, error->detail);
    const auto bytes = *std::get_if<std::uint64_t>(&sized);
    constexpr auto largest = std::numeric_limits<std::uint64_t>::max();
    require(scan.scratch(bytes > largest / 4U ? largest : 4U * bytes));
    require(scan.scan(bytes));
    return {};
}

void keep_entry(std::vector<const surface_index_entry*>& entries, const surface_index_entry& entry, scene_scan& scan) {
    const auto relations = static_cast<std::uint64_t>(entry.dependencies.size()) + entry.incident_records.size();
    std::uint64_t bytes = 128U + 32U * relations;
    for (const auto& id : entry.record_ids)
        bytes += id.size();
    for (const auto& id : entry.space_ids)
        bytes += id.size();
    require(scan.retain(bytes, relations + 1));
    entries.push_back(&entry);
}

scene_surfaces_result read_surfaces(const generation_files& files, scene_scan& scan) {
    const bool stored = files.lease().picture().form == root_form::manifest;
    const auto& storage = files.index();
    std::vector<std::shared_ptr<const index_content>> pages;
    page_account account;
    std::size_t directory_row = 0;
    for (const auto& reference : storage.directory()) {
        if (auto error = charge_page(files, stored, surface_file_kind::directory, reference.sha256, scan))
            return std::move(*error);
        const auto dir = files.directory(directory_row++, account);
        if (const auto* failed = std::get_if<surface_patch_status>(&dir))
            return failed_read(*failed);
        const auto& directory = **std::get_if<std::shared_ptr<const directory_content>>(&dir);
        std::size_t page_row = 0;
        for (const auto& index : directory.pages) {
            if (auto error = charge_page(files, stored, surface_file_kind::index, index.sha256, scan))
                return std::move(*error);
            auto page = files.page(reference.surface_id, directory, page_row++, account);
            if (const auto* failed = std::get_if<surface_patch_status>(&page))
                return failed_read(*failed);
            pages.push_back(std::move(*std::get_if<std::shared_ptr<const index_content>>(&page)));
        }
    }
    std::vector<const surface_index_entry*> entries;
    for (const auto& page : pages)
        for (const auto& entry : page->entries)
            keep_entry(entries, entry, scan);
    return scene_surface_metadata(std::move(pages), std::move(entries));
}

scene_tile_result read_tile(const generation_files& files, map_tile_coord coord, scene_scan& scan) {
    scan.read_tile();
    const auto sized = files.tile_bytes(coord);
    if (const auto* error = std::get_if<surface_storage_failure>(&sized))
        return failed_read(error->status, error->detail);
    require(scan.scan(*std::get_if<std::uint64_t>(&sized)));
    auto read = files.tile(coord);
    if (const auto* error = std::get_if<map_tile_failure>(&read)) {
        const auto& detail = error->first;
        if (detail.has(refusal_field::patch_status))
            return failed_read(static_cast<surface_patch_status>(detail.patch_status()), detail);
        return failed_read(surface_patch_status::corrupt, detail);
    }
    auto& content = *std::get_if<tile_cell::content>(&read);
    if (!content)
        return failed_read(surface_patch_status::missing);
    const auto& lists = content->lists;
    const auto rows = static_cast<std::uint64_t>(lists.placements ? lists.placements->size() : 0) +
                      (lists.spawns ? lists.spawns->size() : 0) +
                      (lists.player_spawns ? lists.player_spawns->size() : 0);
    const auto limit = scan.limits().metadata_rows;
    if (limit >= 0 && rows > static_cast<std::uint64_t>(limit))
        return scene_metadata_failure{status::capacity_exceeded, refusal(reason::work_capacity_exceeded)
                                                                     .budget("MaxMetadataRows")
                                                                     .actual_count(static_cast<std::int64_t>(limit) + 1)
                                                                     .limit(limit)};
    const auto order =
        stable_row_order<map_tile_sculpt>(lists.sculpt, [](const map_tile_sculpt& left, const map_tile_sculpt& right) {
            return left.coord < right.coord ? -1 : (left.coord > right.coord ? 1 : 0);
        });
    for (const auto* row : order)
        require(scan.scan(row->delta_wire_bytes));
    return std::move(content);
}

} // namespace

scene_surfaces_result read_scene_surfaces(const generation_files& files, scene_scan& scan) noexcept {
    return guarded_metadata<scene_surfaces_result>([&] { return read_surfaces(files, scan); });
}

scene_tile_result read_scene_tile(const generation_files& files, map_tile_coord coord, scene_scan& scan) noexcept {
    return guarded_metadata<scene_tile_result>([&] { return read_tile(files, coord, scan); });
}

scene_tile_result read_scene_resident_tile(tile_cell::content tile, bool loaded, scene_scan& scan) noexcept {
    scan.read_tile();
    if (!loaded)
        return scene_metadata_failure{status::incomplete, {}};
    return tile;
}

} // namespace khaoz::worlddata::map
