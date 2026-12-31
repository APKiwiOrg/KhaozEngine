#include "map_random_pages.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_random_window.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/folder_digests.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_foliage_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <set>

namespace map_random {
namespace {
using namespace khaoz::worlddata::map;

scene_scope plant_scope(square place) {
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto x = static_cast<float>(64 * place.x);
    const auto z = static_cast<float>(64 * place.z);
    constexpr float inset = 1.0F / 4096;
    const auto east = x + 64 - inset;
    const auto south = z + 64 - inset;
    return {{{}, {x, z}, {east, south}, {}, {}, roles, {}, {}}, {x, -512, z, east, 512, south}, scene_channels::all};
}

bool meets(const foliage_bounds& bounds, const scene_box& square) {
    return bounds.min_x <= square.max_x && bounds.max_x >= square.min_x && bounds.min_z <= square.max_z &&
           bounds.max_z >= square.min_z;
}

void pose_of(form_writer& out, const scene_generation& generation, scene_dependency_key owner) {
    auto pose = generation.contents().poses.find(owner);
    if (pose == generation.contents().poses.end()) {
        out.null();
        return;
    }
    const auto& placed = pose->second;
    out.array([&] {
        out.number(placed.x);
        out.number(placed.y);
        out.number(placed.z);
        out.number(placed.yaw_radians);
        out.number(placed.scale);
    });
}

scene_dependency_key key_of(const foliage::owner_ref& owner) {
    return {foliage::child_names[static_cast<std::size_t>(owner.kind)], owner.id};
}

} // namespace

std::string old_map::plant_window(square place) const {
    const auto* foliage_block = generation_->lease().picture().root->foliage();
    if (!foliage_block)
        return {};
    const auto scope = plant_scope(place);
    const auto result = plan_scene_foliage(*map_, generation_, scope);
    const auto* window = std::get_if<scene_foliage_window>(&result);
    if (!window) {
        const auto& failure = std::get<scene_foliage_window_failure>(result);
        throw window_refusal{"plant window", static_cast<std::uint8_t>(failure.status), failure.detail, place};
    }

    const auto& metadata = generation_->foliage_metadata();
    const auto placements = metadata.placement_bounds();
    const khaoz::fp::FpScope fp;
    std::string bytes;
    auto hash = digest_stream("");
    form_writer out(fp, bytes, member_order::written, hash);
    out.array([&] {
        for (const auto& layer : foliage_block->layers) {
            std::vector<const foliage::chunk*> chunks;
            for (const auto request : window->chunks) {
                if (request.layer_id != layer.id)
                    continue;
                const auto chunk = std::ranges::find(layer.chunks, request.key, &foliage::chunk::key);
                if (chunk != layer.chunks.end())
                    chunks.push_back(&*chunk);
            }
            std::set<scene_dependency_key, scene_key_less> owners;
            for (const auto& candidate : metadata.owner_bounds(layer.id))
                if (meets(candidate.bounds, scope.draw))
                    owners.insert(candidate.owner);
            if (!chunks.empty())
                for (const auto& candidate : placements)
                    if (meets(candidate.bounds, scope.draw))
                        owners.insert(candidate.owner);
            if (chunks.empty() && owners.empty())
                continue;
            auto projected = layer;
            std::erase_if(projected.owners, [&](const foliage::owner_support& support) {
                return !owners.contains(key_of(support.owner));
            });
            std::erase_if(projected.masks, [&](const foliage::mask& mask) {
                const auto owner = key_of(mask.owner);
                if (!owners.contains(owner))
                    return true;
                const auto& poses = generation_->contents().poses;
                const auto pose = poses.find(owner);
                constexpr effective_transform identity{0, 0, 0, 0, 1};
                const auto bounds =
                    foliage_proxy(fp, pose == poses.end() ? identity : pose->second, mask.footprint, std::nullopt);
                return !meets(bounds, scope.draw);
            });
            foliage::write_layer_projection(out, projected, chunks);
            for (const auto owner : owners) {
                out.text(owner.kind);
                out.text(owner.id);
                pose_of(out, *generation_, owner);
            }
        }
    });
    out.flush();
    return hex_text(hash.digest());
}

plant_window_digests pages::plant_window(place square) const {
    const khaoz::fp::FpScope fp;
    const auto scope = plant_scope({square.x, square.z});
    std::set<place, square_order> density;
    if (const auto* foliage_block = scene_->lease().picture().root->foliage()) {
        for (const auto& chunk : chunks_) {
            const auto layer = std::ranges::find(foliage_block->layers, chunk.layer, &foliage::layer::id);
            if (layer == foliage_block->layers.end())
                continue;
            const auto radius = scene_foliage_radius(*layer, scene_->assets().graph());
            const auto padding = std::get_if<double>(&radius);
            REQUIRE(padding != nullptr);
            auto draw = scope.draw;
            draw.min_x -= *padding;
            draw.max_x += *padding;
            draw.min_z -= *padding;
            draw.max_z += *padding;
            if (meets(foliage_chunk_bounds(fp, *layer, chunk.chunk), draw))
                density.insert(chunk.home);
        }
    }

    auto readable = density;
    readable.insert(square);
    std::set<place, square_order> homes;
    std::string rows;
    form_writer out(fp, rows, member_order::written);
    out.array([&] {
        for (const auto target : readable)
            if (const auto* incoming = reach(target))
                for (const auto& plant : incoming->plants_of(target)) {
                    if (!readable.contains(plant.home))
                        homes.insert(plant.home);
                    out.array([&] {
                        out.integer(target.x);
                        out.integer(target.z);
                        out.integer(plant.layer);
                        out.integer(static_cast<std::int64_t>(plant.kind));
                        out.encoded(plant.id);
                        out.integer(plant.home.x);
                        out.integer(plant.home.z);
                        out.number(plant.bounds.min_x);
                        out.number(plant.bounds.min_z);
                        out.number(plant.bounds.max_x);
                        out.number(plant.bounds.max_z);
                        if (plant.mask_id)
                            out.encoded(*plant.mask_id);
                        else
                            out.null();
                    });
                }
    });
    const auto digests = [&](const auto& squares) {
        std::string bytes;
        form_writer stream(fp, bytes, member_order::written);
        stream.array([&] {
            for (const auto home : squares) {
                stream.integer(home.x);
                stream.integer(home.z);
                if (const auto* owner_entry = entry(home)) {
                    if (const auto& digest = owner_entry->digests[static_cast<std::size_t>(square_kind::plants)])
                        stream.text(hex_text(*digest));
                    else
                        stream.null();
                } else
                    stream.null();
            }
        });
        return bytes;
    };
    return {std::string(settings_->digest()), digests(readable), digests(homes), std::move(rows)};
}

TEST_CASE("a distant mask support changes only the far home plants digest" *
          doctest::test_suite("map_random_contracts")) {
    const auto sample = row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    const linked_prefabs prefabs;
    const auto* variant = prefabs.for_seed(19);
    REQUIRE(variant != nullptr);
    world map(sample, 19, variant);
    auto before_document = map.document();
    bool changed_support = false;
    for (std::size_t edit = 0; edit < map.edit_count(); ++edit) {
        if (map.edit().name == describe(edit_kind::mask_support).name) {
            changed_support = true;
            break;
        }
        before_document = map.document();
    }
    REQUIRE(changed_support);
    const old_map before(before_document, variant->files);
    const old_map after(map.document(), variant->files, before.models());
    folder_budget budget;
    const auto before_files = convert_folder(before.map(), before.models(), budget, convert_work::write_only);
    const auto after_files = convert_folder(after.map(), after.models(), budget, convert_work::write_only);
    REQUIRE(std::holds_alternative<converted_folder>(before_files));
    REQUIRE(std::holds_alternative<converted_folder>(after_files));
    const pages before_pages(std::get<converted_folder>(before_files).files, before.models());
    const pages after_pages(std::get<converted_folder>(after_files).files, after.models());

    CHECK(before.plant_window({-1, -1}) != after.plant_window({-1, -1}));
    const auto previous = before_pages.plant_window({-1, -1});
    const auto current = after_pages.plant_window({-1, -1});
    CHECK(previous.settings == current.settings);
    CHECK(previous.density == current.density);
    CHECK(previous.rows == current.rows);
    CHECK(previous.far_homes != current.far_homes);
}

} // namespace map_random
