#include "folder_square_ground.hpp"

#include "answer_errors.hpp"
#include "floor_places.hpp"
#include "patch_storage.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "scene_demand.hpp"
#include "surface_ranges.hpp"

#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <optional>
#include <ranges>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

const standalone_transform* transform_in(const square_ground& ground, scene_dependency_key key) noexcept {
    const auto* block = dynamic_cast<const resource_transforms_block*>(ground.transforms.get());
    if (block == nullptr)
        return nullptr;
    for (const auto& row : block->rows())
        if (row.kind == key.kind && row.owner_id == key.id)
            return &row;
    return nullptr;
}

namespace {

constexpr effective_transform standing{0, 0, 0, 0, 1};

void place_patches(square_ground& ground, std::span<const map_surface> settings_floors) {
    const auto name_of = [](const map_surface& floor) { return floor.ground.id; };
    for (auto& row : ground.patches) {
        const auto key = row->key();
        const auto own = std::ranges::find(ground.floors, key.surface_id, name_of);
        const auto shared = std::ranges::lower_bound(settings_floors, key.surface_id, ordinal_less{}, name_of);
        const bool is_shared = shared != settings_floors.end() && shared->ground.id == key.surface_id;
        if (own == ground.floors.end() && !is_shared)
            reject(refusal(refusal_reason::reference_missing).surface_id(key.surface_id));
        const auto& surface = own != ground.floors.end() ? *own : *shared;
        surface_slot_rect cells{};
        require(patch_cells(row->patch.data(), cells));
        const auto* moved = transform_in(ground, {"Surface", key.surface_id});
        const auto bounds = scene_value(scene_rectangle({cells.min_x, cells.min_z, cells.max_x, cells.max_z},
                                                        surface.ground.frame, moved ? moved->pose : standing));
        row->resource.key = {"Patch", row->id};
        row->resource.bounds = bounds;
    }
}

} // namespace

std::unique_ptr<square_ground> decode_square_ground(square_place place, const things_piece* things,
                                                    const ground_piece* source, const row_form& form,
                                                    std::span<const map_surface> settings_floors,
                                                    folder_budget& budget) {
    const auto take = [&](std::uint64_t bytes) {
        if (!budget.charge(bytes))
            throw budget_exceeded{};
    };
    constexpr std::uint64_t own_bytes = sizeof(square_ground) + 3 * sizeof(std::unique_ptr<const square_ground>);
    take(own_bytes);
    auto ground = std::make_unique<square_ground>();
    ground->place = place;
    ground->bytes = own_bytes;
    if (things) {
        const auto floors = things->of(thing_list::surface);
        for (const auto text : floors) {
            // A floor that has moved stands in the lists of places too.
            const auto bytes = row_form::typed_bytes(text.size()) + floor_places::floor_bytes;
            take(bytes);
            ground->bytes += bytes;
            auto read = read_surfaces(json_value::document(std::string("[").append(text).append("]")));
            if (auto& floor = read.front().surface; floor)
                ground->floor_rows.push_back(std::make_unique<const root_surface>(std::move(*floor)));
        }
        ground->floors.reserve(floors.size());
        for (const auto& row : ground->floor_rows)
            ground->floors.push_back(map_surface_of(*row));
        const auto typed = [&](thing_list list) -> std::unique_ptr<const root_block> {
            const auto rows = things->of(list);
            if (rows.empty())
                return nullptr;
            std::uint64_t size = 0;
            for (const auto text : rows)
                size += text.size();
            const auto bytes = row_form::typed_bytes(size);
            take(bytes);
            ground->bytes += bytes;
            return form.read(list, rows);
        };
        ground->transforms = typed(thing_list::transform);
        ground->storeys = typed(thing_list::storey);
    }
    if (source) {
        const auto& rows = source->patches;
        take(rows.size() * sizeof(std::unique_ptr<folder_patch>));
        ground->bytes += rows.size() * sizeof(std::unique_ptr<folder_patch>);
        ground->patches.reserve(rows.size());
        for (const auto text : rows) {
            const auto before = budget.used();
            take(row_form::typed_bytes(text.size()));
            auto patch = row_form::read_patch(text);
            const auto digest = surface_patch_digest(patch);
            if (const auto* refused = std::get_if<refusal>(&digest))
                reject(*refused);
            const auto key = patch.data().key;
            auto row = std::make_unique<folder_patch>(place, std::move(patch), scene_patch_id(key));
            row->source_bytes = text.size();
            row->resource.digest = tiles::digest_hex(std::get<digest256>(digest));
            const auto kept = sizeof(folder_patch) + row->id.capacity() + 1 + row->resource.digest.capacity() + 1 +
                              patch_storage::retained_bytes(row->patch);
            ground->patches.push_back(std::move(row));
            budget.release(budget.used() - before);
            take(kept);
            ground->bytes += kept;
        }
    }
    place_patches(*ground, settings_floors);
    return ground;
}

} // namespace khaoz::worlddata::map
