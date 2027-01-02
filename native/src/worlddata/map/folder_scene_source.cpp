#include "folder_scene_source.hpp"

#include "answer_errors.hpp"
#include "folder_refusal.hpp"
#include "map_json.hpp"
#include "refusal_error.hpp"
#include "scene_demand.hpp"
#include "scene_ground_search.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// The key that the name of a patch stands for, which is surface/x/z.
std::optional<patch_key_view> key_of_patch(std::string_view id) {
    const auto z = id.rfind('/');
    if (z == std::string_view::npos || z == 0)
        return std::nullopt;
    const auto x = id.rfind('/', z - 1);
    if (x == std::string_view::npos)
        return std::nullopt;
    const auto slot_x = canonical_int64(id.substr(x + 1, z - x - 1));
    const auto slot_z = canonical_int64(id.substr(z + 1));
    if (!slot_x || !slot_z)
        return std::nullopt;
    return patch_key_view{id.substr(0, x), *slot_x, *slot_z};
}

/// The keys of an answer, up to the number that the window may select.
class key_list {
  public:
    explicit key_list(std::size_t maximum) : maximum_(maximum) {}

    void add(const scene_resource& row) {
        if (keys_.size() >= maximum_)
            throw limit_reached(refusal(refusal_reason::work_capacity_exceeded)
                                    .budget("MaxSelectedResources")
                                    .actual_count(static_cast<std::int64_t>(keys_.size()) + 1)
                                    .limit(static_cast<std::int64_t>(maximum_)));
        keys_.push_back(row.key);
    }
    [[nodiscard]] std::vector<scene_dependency_key> sorted() && {
        std::ranges::sort(keys_, scene_key_less{});
        return std::move(keys_);
    }

  private:
    std::size_t maximum_;
    std::vector<scene_dependency_key> keys_;
};

} // namespace

folder_scene_result folder_scene_source::open(std::string_view directory, std::shared_ptr<const verified_assets> assets,
                                              std::uint64_t limit) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_scene_result {
        if (!assets)
            return folder_failure{folder_fault::missing_target, {folder_kind::models}};
        return open(std::make_shared<const folder_library>(std::string(directory), std::move(assets)), limit);
    });
}

folder_scene_result folder_scene_source::open(std::shared_ptr<const folder_library> library,
                                              std::uint64_t limit) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_scene_result {
        auto loads = std::make_shared<folder_scene_loads>(std::move(library), limit);
        return std::make_shared<const folder_scene_source>(std::move(loads));
    });
}

void folder_scene_source::compare_manifest(const open_map*) const {}

const scene_resource* folder_scene_source::row(scene_dependency_key key) const {
    if (key.kind == "Patch") {
        const auto patch = key_of_patch(key.id);
        const auto* found =
            patch ? loads_->settled([&](folder_scene_rows& rows) { return rows.patch(*patch); }) : nullptr;
        return found != nullptr ? &found->resource : nullptr;
    }
    if (key.kind == "Foliage") {
        const auto* found = loads_->settled([&](folder_scene_rows&) { return loads_->chunks().named(key.id); });
        return found != nullptr ? &found->resource : nullptr;
    }
    return loads_->settled([&](folder_scene_rows&) { return loads_->owners().row(key); });
}

const scene_owner* folder_scene_source::owner(std::string_view id) const {
    return loads_->settled([&](folder_scene_rows&) { return loads_->owners().owner(id); });
}

std::optional<scene_patch> folder_scene_source::patch(std::string_view id) const {
    const auto key = key_of_patch(id);
    const auto* found = key ? loads_->settled([&](folder_scene_rows& rows) { return rows.patch(*key); }) : nullptr;
    if (found == nullptr)
        return std::nullopt;
    surface_slot_rect cells{};
    require(patch_cells(found->patch.data(), cells));
    return scene_patch{found->id, found->key(), cells};
}

std::vector<patch_key_view> folder_scene_source::patches_of(std::string_view surface) const {
    std::vector<patch_key_view> keys;
    for (const auto* patch : loads_->settled([&](folder_scene_rows& rows) { return rows.patches_of(surface); }))
        keys.push_back(patch->key());
    return keys;
}

std::vector<patch_key_view> folder_scene_source::patches_in(std::string_view surface,
                                                            std::span<const surface_slot_rect> slots) const {
    std::vector<patch_key_view> keys;
    for (const auto* patch : loads_->settled([&](folder_scene_rows& rows) { return rows.patches_in(surface, slots); }))
        keys.push_back(patch->key());
    std::ranges::sort(keys, surface_detail::key_less{});
    return keys;
}

const map_surface* folder_scene_source::surface(std::string_view id) const {
    // No row names the home of a floor for the building that it stands in.
    if (loads_->owners().has({"Surface", id}))
        return nullptr;
    return loads_->settled([&](folder_scene_rows& rows) { return rows.surface(id); });
}

std::optional<patch_key_view> folder_scene_source::record(std::string_view id) const {
    const auto* holder = loads_->settled([&](folder_scene_rows& rows) { return rows.record(id); });
    return holder != nullptr ? std::optional(holder->key()) : std::nullopt;
}

const standalone_transform* folder_scene_source::pose(scene_dependency_key key) const {
    return loads_->settled([&](folder_scene_rows& rows) { return rows.pose(key); });
}

const prefab_storey* folder_scene_source::storey(std::string_view id) const {
    return loads_->settled([&](folder_scene_rows& rows) { return rows.storey(id); });
}

bool folder_scene_source::is_global(scene_dependency_key key) const {
    return loads_->settled([&](folder_scene_rows&) { return loads_->owners().is_global(key); });
}

std::vector<scene_dependency_key> folder_scene_source::touching(scene_box box, scene_channels channels,
                                                                scene_row_filter filter, std::size_t maximum,
                                                                std::uint64_t& visits) const {
    loads_->prepare_once(box);
    const auto patches = loads_->settled(
        [&](folder_scene_rows& rows) { return loads_->owners().where_they_paint(rows.touching(box, channels), box); });
    const auto owned =
        loads_->settled([&](folder_scene_rows&) { return loads_->owners().touching(box, channels, filter); });
    std::vector<const folder_chunk*> chunks;
    if ((static_cast<unsigned>(channels) & static_cast<unsigned>(scene_channels::foliage)) != 0)
        chunks = loads_->settled([&](folder_scene_rows&) { return loads_->chunks().touching(box); });
    visits += patches.size() + owned.size() + chunks.size();
    key_list matches(maximum);
    for (const auto* patch : patches)
        if (filter.accepts(filter.context, patch->resource))
            matches.add(patch->resource);
    for (const auto* row : owned)
        matches.add(*row);
    for (const auto* chunk : chunks)
        if (filter.accepts(filter.context, chunk->resource))
            matches.add(chunk->resource);
    return std::move(matches).sorted();
}

std::vector<scene_dependency_key> folder_scene_source::found_by(const scene_ground_search& window, std::size_t maximum,
                                                                std::uint64_t& visits) const {
    const auto& box = window.own_box();
    loads_->prepare_once(box);
    const auto patches = loads_->settled([&](folder_scene_rows& rows) {
        return loads_->owners().where_they_paint(rows.searched(window), box,
                                                 window.placed() ? nullptr : &window.extent());
    });
    // What belongs to a building or an object is found by its box alone.
    const scene_row_filter ground{nullptr, [](const void*, const scene_resource& row) {
                                      return row.key.kind == "Surface" || row.key.kind == "Record" ||
                                             row.key.kind == "Patch";
                                  }};
    const auto owned = loads_->settled(
        [&](folder_scene_rows&) { return loads_->owners().touching(box, scene_channels::terrain, ground); });
    visits += patches.size() + owned.size();
    key_list matches(maximum);
    for (const auto* patch : patches)
        if (window.finds(patch->resource))
            matches.add(patch->resource);
    for (const auto* row : owned)
        matches.add(*row);
    return std::move(matches).sorted();
}

std::vector<scene_painter> folder_scene_source::painters_near(const membership_rect& window) const {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    const fp::FpScope fp;
    const scene_box box{window.minimum.x.to_double(fp), -infinity, window.minimum.z.to_double(fp),
                        window.maximum.x.to_double(fp), infinity,  window.maximum.z.to_double(fp)};
    loads_->prepare_once(box);
    return loads_->settled([&](folder_scene_rows&) { return loads_->owners().painters_near(box); });
}

std::span<const prefab_reference* const> folder_scene_source::roofs_of(scene_dependency_key key) const {
    return loads_->settled([&](folder_scene_rows&) { return loads_->owners().roofs_of(key); });
}

const scene_roofs& folder_scene_source::map_roofs() const {
    return *loads_->settled([&](folder_scene_rows&) { return loads_->owners().roofs(); });
}

std::optional<scene_chunk> folder_scene_source::chunk(std::string_view id) const {
    const auto* found = loads_->settled([&](folder_scene_rows&) { return loads_->chunks().named(id); });
    return found != nullptr ? std::optional(scene_chunk{found->layer, found->chunk.key}) : std::nullopt;
}

} // namespace khaoz::worlddata::map
