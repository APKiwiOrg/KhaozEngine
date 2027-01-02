#include "scene_generation.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "composed_source.hpp"
#include "foliage_pack_source.hpp"
#include "map_tile_buckets.hpp"
#include "map_write.hpp"
#include "prefab_identity.hpp"
#include "root_digest.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_capture.hpp"
#include "scene_ground_search.hpp"
#include "scene_owner_capture.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <filesystem>
#include <iterator>
#include <limits>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {

std::vector<patch_key_view> scene_native_rows::patches_in(std::string_view surface,
                                                          std::span<const surface_slot_rect> slots) const {
    std::vector<patch_key_view> keys;
    const auto found = by_surface.find(surface);
    if (found == by_surface.end())
        return keys;

    const auto& rows = found->second;
    const bool multiple = slots.size() > 1;
    std::set<patch_key_view, surface_detail::key_less> unique;
    const auto coordinates = [](const surface_index_entry* entry) {
        return std::pair{entry->key.slot_z, entry->key.slot_x};
    };
    for (const auto& range : slots) {
        if (!range.valid())
            continue;
        auto at = std::ranges::lower_bound(rows, std::pair{range.min_z, range.min_x}, {}, coordinates);
        while (at != rows.end()) {
            const auto key = (*at)->key.view();
            if (key.slot_z >= range.max_z)
                break;
            if (range.contains(key.slot_x, key.slot_z)) {
                if (multiple)
                    unique.insert(key);
                else
                    keys.push_back(key);
                ++at;
            } else {
                const auto z = key.slot_z + (key.slot_x >= range.max_x ? 1 : 0);
                at = std::ranges::lower_bound(std::next(at), rows.end(), std::pair{z, range.min_x}, {}, coordinates);
            }
        }
    }
    if (multiple)
        keys.assign(unique.begin(), unique.end());
    return keys;
}

namespace {

using reason = refusal_reason;

std::string_view digest_value(const root_digest& source) {
    if (const auto* hash = std::get_if<std::string>(&source))
        return *hash;
    if (const auto* failed = std::get_if<digest_refusal>(&source))
        reject(*failed->detail);
    reject(refusal(reason::prefab_state_unreadable));
}

std::string resident_digest(std::string_view root, const map_picture& picture, std::span<const root_tile> tiles,
                            std::span<const scene_resource* const> rows) {
    const fp::FpScope scope;
    sha256_stream hash;
    std::string text;
    form_writer writer(scope, text, member_order::written, hash);
    writer.array([&] {
        writer.text(root);
        writer.text(picture.snapshot_id);
        for (const auto& tile : tiles) {
            writer.integer(tile.x);
            writer.integer(tile.z);
            writer.text(tile.hash);
        }
        for (const auto* row : rows) {
            writer.text(row->key.kind);
            writer.text(row->key.id);
            writer.text(row->digest);
        }
    });
    writer.flush();
    return hex_text(hash.digest());
}

template <typename T> T metadata_value(std::variant<T, scene_metadata_failure> value) {
    if (auto* ready = std::get_if<T>(&value))
        return std::move(*ready);
    if (auto* failed = std::get_if<scene_metadata_failure>(&value))
        throw scene_failure(std::move(*failed));
    reject(refusal(reason::prefab_state_unreadable));
}

struct resident_tile_rows {
    resident_tile_rows(map_tile_lists rows, map_tile_grid grid) : lists(std::move(rows)), buckets(lists, grid) {}

    map_tile_lists lists;
    map_tile_buckets buckets;
};

} // namespace

std::string scene_patch_id(patch_key_view key) {
    std::string id(key.surface_id);
    id.push_back('/');
    with_signed_decimal(key.slot_x, [&](auto text) { id.append(text); });
    id.push_back('/');
    with_signed_decimal(key.slot_z, [&](auto text) { id.append(text); });
    return id;
}

class scene_capture {
  public:
    scene_capture(scene_generation& output, const open_map& map, scene_scan& scan,
                  const scene_observer& observer) noexcept
        : output_(output), map_(map), scan_(scan), observer_(observer), picture_(output.lease().picture()),
          root_(*picture_.root) {}

    void run() {
        validate_scene_limits(scan_.limits());
        const auto stored = picture_.form == root_form::manifest;
        std::optional<resident_tile_rows> resident;
        if (stored) {
            require(scan_.admit_tiles(root_.tiles().size()));
            attest_scene_manifest(map_, output_.lease(), scan_);
        } else {
            const map_tile_grid grid{root_.tile_size(), root_.sculpt_cell_size()};
            resident.emplace(scene_value(read_map_document_lists(root_)), grid);
            require(scan_.admit_tiles(resident->buckets.tiles.size()));
            admit_resident_scene_patches(root_, scan_);
        }
        require_scene_roots(root_, output_.assets().graph());
        // An observer hears of every thing first, so that one bad plant row does not hide the other names.
        const bool watched = observer_.all_seen != nullptr;
        if (!watched)
            require_scene_foliage(root_, output_.assets().graph());
        const auto world = checked_scene_world(root_);
        auto files = scene_value(generation_files::open(map_lease::of(output_.lease_)));
        const auto& metadata = output_.surface_metadata_.emplace(metadata_value(read_scene_surfaces(files, scan_)));
        const fp::FpScope root_fp;
        output_.root_digest_ = stored ? std::string(digest_value(root_.native_digest()))
                                      : scene_value(scene_metadata_root_digest(root_, root_fp));

        auto registry = scene_value(prefab_identity_registry::start(root_));
        scene_foliage_capture foliage(root_.foliage(), output_.assets().graph(), output_.contents_, scan_,
                                      output_.foliage_);
        scene_owner_capture owners(picture_.root, owner_lists_of(output_.lease()), output_.assets_,
                                   output_.root_digest_, world, output_.contents_, scan_, foliage, observer_);
        owners.capture_paint(output_.paint_);
        capture_native(owners, *registry, world, foliage, metadata.entries());
        std::vector<root_tile> tile_hashes;
        if (resident) {
            tile_hashes.reserve(resident->buckets.tiles.size());
            for (auto& [coord, selected] : resident->buckets.tiles) {
                scan_.read_tile();
                for (const auto* placed : selected.placements)
                    add_placement(owners, *registry, resident->lists, *placed, coord);
                tile_hashes.push_back(
                    {coord.x, coord.z, scene_value(hash_map_tile(resident->lists, std::move(selected)))});
            }
        } else {
            for (const auto& row : root_.tiles()) {
                const map_tile_coord coord{row.x, row.z};
                const auto content = metadata_value(read_scene_tile(files, coord, scan_));
                const auto& lists = content->lists;
                const auto& placements = lists.placements;
                if (!placements)
                    reject(refusal(reason::prefab_state_unreadable));
                for (const auto& placed : *placements)
                    add_placement(owners, *registry, lists, placed, coord);
            }
        }
        if (auto error = registry->finish())
            reject(*error);
        owners.add_globals(output_.native_.records);
        if (watched)
            require_scene_foliage(root_, output_.assets().graph());
        foliage.publish_rows();
        attest_scene_manifest(map_, output_.lease(), scan_);
        output_.ordered_.reserve(output_.contents_.rows.size());
        for (const auto& [key, row] : output_.contents_.rows)
            output_.ordered_.push_back(&row);
        output_.digest_ = stored ? picture_.file_sha256
                                 : resident_digest(output_.root_digest_, picture_, tile_hashes, output_.ordered_);
        foliage.finish();
        if (root_.foliage())
            output_.foliage_source_ = scene_value(foliage::foliage_pack_source::open(output_.lease_));
        output_.paint_.finish(output_, scan_);
        output_.spatial_.build(output_.ordered_, output_.paint_.bounds());
    }

  private:
    void add_placement(scene_owner_capture& owners, prefab_identity_registry& registry, const map_tile_lists& lists,
                       const std::optional<map_tile_placement>& placed, map_tile_coord coord) {
        if (!placed)
            reject(refusal(reason::prefab_state_unreadable));
        const auto id = lists.view(placed->id).value_or("");
        if (auto error = registry.add_placement({id, placed->numeric_id}))
            reject(*error);
        owners.add_placement(effective_placement(lists, *placed), coord);
    }

    void capture_native(const scene_owner_capture& owners, prefab_identity_registry& registry, scene_box world,
                        scene_foliage_capture& foliage, std::span<const surface_index_entry* const> entries) {
        auto& native = output_.native_;
        auto& rows = output_.contents_;
        for (const auto* entry : entries)
            for (const auto& record : entry->record_ids)
                if (auto error = registry.add_record({record, entry->key.view()}))
                    reject(*error);
        for (const auto& column : root_.surfaces())
            require(scan_.retain(128U + column.id.value_or("").size()));
        for (const auto* entry : entries) {
            const auto key = entry->key.view();
            const auto* surface = output_.lease().surface(key.surface_id);
            if (!surface)
                reject(refusal(reason::reference_missing).surface_id(key.surface_id));
            const auto pose = owners.native_pose({"Surface", key.surface_id});
            const lattice_rect cells{entry->cells.min_x, entry->cells.min_z, entry->cells.max_x, entry->cells.max_z};
            const auto bounds = scene_value(scene_rectangle(cells, surface->ground.frame, pose));
            const auto id = scene_patch_id(key);
            rows.add_native({"Patch", id}, {}, bounds, entry->semantic_sha256);
            native.patches.try_emplace(id, entry);
            native.by_surface[key.surface_id].push_back(entry);
            for (const auto& record : entry->record_ids)
                native.records.try_emplace(record, key);
        }
        for (auto& floor : native.by_surface)
            std::ranges::sort(floor.second, surface_detail::key_less{},
                              [](const auto* entry) { return entry->key.view(); });
        for (const auto& surface : picture_.surfaces)
            if (!native.by_surface.contains(surface.ground.id)) {
                const auto digest = surface.row->semantic_sha256.value_or("");
                rows.add_native({"Surface", surface.ground.id}, {}, world, digest);
            }
        for (const auto* entry : entries) {
            const auto* surface = output_.lease().surface(entry->key.surface_id);
            const lattice_rect cells{entry->cells.min_x, entry->cells.min_z, entry->cells.max_x, entry->cells.max_z};
            foliage.add_floor(surface->ground.id, surface->ground.role, cells, surface->ground.frame,
                              owners.native_pose({"Surface", surface->ground.id}));
        }
        for (const auto& surface : picture_.surfaces)
            foliage.add_native({"Surface", surface.ground.id}, owners.native_pose({"Surface", surface.ground.id}));
        for (const auto* entry : entries)
            for (const auto& record : entry->record_ids)
                foliage.add_native({"Record", record}, owners.native_pose({"Record", record}));
        if (const auto* poses = root_.resource_transforms())
            for (const auto& row : poses->rows())
                native.poses.try_emplace(scene_dependency_key{row.kind, row.owner_id}, &row);
        const fp::FpScope fp;
        for (const auto& surface : picture_.surfaces) {
            const std::string_view id = surface.ground.id;
            const auto size = surface.ground.frame.lattice.cell_unit_metres;
            exact_value cell;
            require(exact_value::make(size.numerator, size.denominator, cell));
            double scale = 1;
            double farthest = 0;
            if (const auto pose = native.poses.find({"Surface", id}); pose != native.poses.end()) {
                native.posed_floors = true;
                scale = pose->second->pose.scale;
                if (const auto patches = native.by_surface.find(id); patches != native.by_surface.end())
                    for (const auto* entry : patches->second)
                        farthest = std::max(farthest, farthest_cell(entry->cells));
            }
            native.search_reach =
                std::max(native.search_reach, search_reach(fp, {cell.to_double(fp), scale, farthest}));
        }
    }

    scene_generation& output_;
    const open_map& map_;
    scene_scan& scan_;
    const scene_observer& observer_;
    const map_picture& picture_;
    const map_root& root_;
};

void scene_generation::compare_manifest(const open_map* map) const {
    if (map == nullptr)
        reject(refusal(reason::prefab_state_unreadable));
    scene_scan unlimited({.scanned_bytes = std::numeric_limits<std::int64_t>::max()});
    attest_scene_manifest(*map, *lease_, unlimited);
}

std::optional<scene_whole_counts> scene_generation::whole_counts() const noexcept {
    return scene_whole_counts{contents_.owners.size(), contents_.foliage_chunks.size(), native_.patches.size()};
}

const scene_resource* scene_generation::row(scene_dependency_key key) const {
    const auto found = contents_.rows.find(key);
    return found == contents_.rows.end() ? nullptr : &found->second;
}

const scene_owner* scene_generation::owner(std::string_view id) const {
    const auto found = contents_.owners.find(id);
    return found == contents_.owners.end() ? nullptr : &found->second;
}

std::optional<scene_patch> scene_generation::patch(std::string_view id) const {
    const auto found = native_.patches.find(id);
    if (found == native_.patches.end())
        return {};
    return scene_patch{found->first, found->second->key.view(), found->second->cells};
}

std::vector<patch_key_view> scene_generation::patches_of(std::string_view surface) const {
    std::vector<patch_key_view> keys;
    const auto found = native_.by_surface.find(surface);
    if (found == native_.by_surface.end())
        return keys;
    keys.reserve(found->second.size());
    for (const auto* entry : found->second)
        keys.push_back(entry->key.view());
    return keys;
}

std::vector<patch_key_view> scene_generation::patches_in(std::string_view surface,
                                                         std::span<const surface_slot_rect> slots) const {
    std::vector<patch_key_view> keys;
    const auto found = native_.by_surface.find(surface);
    if (found == native_.by_surface.end())
        return keys;
    for (const auto* entry : found->second)
        if (const auto key = entry->key.view();
            std::ranges::any_of(slots, [&](const auto& slot) { return slot.contains(key.slot_x, key.slot_z); }))
            keys.push_back(key);
    return keys;
}

std::optional<patch_key_view> scene_generation::record(std::string_view id) const {
    const auto found = native_.records.find(id);
    return found == native_.records.end() ? std::nullopt : std::optional(found->second);
}

const standalone_transform* scene_generation::pose(scene_dependency_key key) const {
    const auto found = native_.poses.find(key);
    return found == native_.poses.end() ? nullptr : found->second;
}

std::optional<std::span<const prefab_storey>> scene_generation::storeys() const noexcept {
    const auto* intent = root()->building_intent();
    return intent != nullptr ? std::span(intent->data().storeys) : std::span<const prefab_storey>();
}

const prefab_storey* scene_generation::storey(std::string_view id) const {
    const auto rows = storeys().value_or(std::span<const prefab_storey>());
    const auto found = std::ranges::find(rows, id, &prefab_storey::id);
    return found != rows.end() ? &*found : nullptr;
}

bool scene_generation::is_global(scene_dependency_key key) const { return contents_.globals.contains(key); }

std::vector<scene_dependency_key> scene_generation::touching(scene_box box, scene_channels, scene_row_filter filter,
                                                             std::size_t maximum, std::uint64_t& visits) const {
    return spatial_.query(box, filter, maximum, visits);
}

std::vector<scene_dependency_key> scene_generation::found_by(const scene_ground_search& window, std::size_t maximum,
                                                             std::uint64_t& visits) const {
    return spatial_.query(window.box(native_.search_reach, native_.posed_floors), window.filter(), maximum, visits);
}

std::span<const prefab_reference* const> scene_generation::roofs_of(scene_dependency_key key) const {
    const auto found = contents_.roof_annotations.find(key);
    if (found == contents_.roof_annotations.end())
        return {};
    return found->second;
}

std::optional<scene_chunk> scene_generation::chunk(std::string_view id) const {
    const auto found = contents_.foliage_chunks.find(id);
    if (found == contents_.foliage_chunks.end())
        return {};
    return scene_chunk{found->second.first, found->second.second};
}

scene_capture_result scene_generation::capture(const open_map& map, std::shared_ptr<const verified_assets> assets,
                                               scene_scan_limits limits, const scene_observer& observer) noexcept {
    scene_scan scan(limits);
    const auto failed = [&](scene_status status, std::optional<refusal> error = {}) -> scene_capture_result {
        return scene_capture_failure{status, scan.work(false), std::move(error)};
    };
    try {
        if (!assets)
            return failed(scene_status::invalid);
        auto lease = std::make_shared<const map_lease>(map.lease());
        auto generation =
            std::shared_ptr<scene_generation>(new scene_generation(std::move(lease), std::move(assets), limits));
        scene_capture(*generation, map, scan, observer).run();
        generation->work_ = scan.work(true);
        return std::shared_ptr<const scene_generation>(std::move(generation));
    } catch (scene_refused& error) {
        return failed(error.status, std::move(error.detail));
    } catch (refusal_error& error) {
        return failed(scene_classify(error.detail), std::move(error.detail));
    } catch (limit_reached& error) {
        return failed(scene_classify(error.detail), std::move(error.detail));
    } catch (const not_exact&) {
        return failed(scene_status::not_representable);
    } catch (const std::filesystem::filesystem_error&) {
        return failed(scene_status::corrupt);
    } catch (const std::bad_alloc&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    }
}

} // namespace khaoz::worlddata::map
