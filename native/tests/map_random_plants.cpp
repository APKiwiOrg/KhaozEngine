#include "map_prefab_inventory_trace.hpp"
#include "map_random_pages.hpp"
#include "map_random_window.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_digests.hpp"
#include "worlddata/map/membership_coordinates.hpp"
#include "worlddata/map/plant_raster.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_foliage_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <ostream>
#include <set>

namespace map_random {
namespace {
using namespace khaoz::worlddata::map;

scene_scope plant_scope(square place, const space_query_limits& limits = {}) {
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto x = static_cast<float>(64 * place.x);
    const auto z = static_cast<float>(64 * place.z);
    constexpr float inset = 1.0F / 4096;
    const auto east = x + 64 - inset;
    const auto south = z + 64 - inset;
    return {
        {{}, {x, z}, {east, south}, {}, {}, roles, {}, limits}, {x, -512, z, east, 512, south}, scene_channels::all};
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

std::string old_map::plant_window(square place, counters* shown) const {
    const auto* foliage_block = generation_->lease().picture().root->foliage();
    if (!foliage_block)
        return {};
    const auto scope = plant_scope(place, limits_);
    const auto result = plan_scene_foliage(*map_, generation_, scope);
    const auto* window = std::get_if<scene_foliage_window>(&result);
    if (!window) {
        const auto& failure = std::get<scene_foliage_window_failure>(result);
        throw window_refusal{"plant window", static_cast<std::uint8_t>(failure.status), failure.detail, place};
    }

    const std::set<scene_dependency_key, scene_key_less> owners(window->owners.begin(), window->owners.end());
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
            if (chunks.empty())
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
                return !meets(bounds, window->dependency_scope.draw);
            });
            foliage::write_layer_projection(out, projected, chunks);
            if (shown)
                (*shown)["plants"] += chunks.size();
        }
        for (const auto owner : owners) {
            out.text(owner.kind);
            out.text(owner.id);
            pose_of(out, *generation_, owner);
        }
    });
    out.flush();
    return hex_text(hash.digest());
}

plant_window_digests pages::plant_window(place square) const {
    const khaoz::fp::FpScope fp;
    const auto scope = plant_scope({square.x, square.z});
    std::set<place, square_order> readable{square};
    std::set<place, square_order> owner_homes;
    const auto add_owner_home = [&](scene_dependency_key key) {
        if (key.kind != "Placement")
            return;
        auto row = objects_.find(edit_subject_key(key.kind, key.id));
        if (row == objects_.end()) {
            const auto resource = scene_->contents().rows.find(key);
            if (resource != scene_->contents().rows.end() && resource->second.owner)
                row = objects_.find(*resource->second.owner);
        }
        if (row != objects_.end())
            owner_homes.insert(row->second.home);
    };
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
            plant_chunk_view view({0, 0});
            view.layer = &*layer;
            view.chunk = chunk.chunk;
            const auto rectangle = plant_chunk_rectangle(fp, view);
            if (!rectangle)
                throw not_exact(exact_status::overflow);
            const foliage_bounds bounds{rectangle->min_x, rectangle->min_z, rectangle->max_x, rectangle->max_z};
            if (!meets(bounds, draw))
                continue;
            readable.insert(chunk.home);
            if (plant_known_off_raster(fp, *layer, *rectangle))
                continue;
            const auto& metadata = scene_->foliage_metadata();
            const auto floors = metadata.floors_for(fp, *layer, chunk.chunk);
            const auto halo = 3.0 * floors.cell + 0.01 + floors.clearance;
            const auto read_scope = foliage_scope(bounds.padded(halo), scope.surfaces.limits);
            membership_rect area{};
            REQUIRE(scope_rectangle(read_scope, area) == exact_status::ok);
            const auto touched = plant_squares(foliage_envelope(fp, area));
            for (auto z = touched.first.z; z <= touched.last.z; ++z)
                for (auto x = touched.first.x; x <= touched.last.x; ++x)
                    readable.insert({x, z});
            for (const auto owner : metadata.owners_for(fp, *layer, area))
                add_owner_home(owner);
        }
    }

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
    const auto digests = [&](const auto& squares, square_kind kind) {
        std::string bytes;
        form_writer stream(fp, bytes, member_order::written);
        stream.array([&] {
            for (const auto home : squares) {
                stream.integer(home.x);
                stream.integer(home.z);
                if (const auto* owner_entry = entry(home)) {
                    if (const auto& digest = owner_entry->digests[static_cast<std::size_t>(kind)])
                        stream.text(hex_text(*digest));
                    else
                        stream.null();
                } else
                    stream.null();
            }
        });
        return bytes;
    };
    return {std::string(settings_->digest()), digests(readable, square_kind::plants),
            digests(homes, square_kind::plants), std::move(rows), digests(owner_homes, square_kind::solid)};
}

namespace {

row& fixture_masks(row& document) {
    return document.get("foliage").get("layers").elements().front().get("exceptionMasks");
}

void place_fixture_owner(row& document, double x) {
    auto& placements = document.get("placements").elements();
    const auto owner = std::ranges::find_if(
        placements, [](const row& placement) { return placement.get("id").text() == "plant-mask-owner"; });
    REQUIRE(owner != placements.end());
    owner->set("x", row::number(x));
}

void add_fixture_mask(row& document, double minimum_x, double maximum_x) {
    auto mask = row::read(R"({"id":"fixture-mask","owner":{"scope":"World","kind":"Placement","id":"plant-mask-owner"},
        "support":{"kind":"Surface","surfaceId":"ledge"},"kind":"RoofAbove",
        "footprint":{"minX":0,"minZ":-1,"maxX":1,"maxZ":0.5}})");
    mask.get("footprint").set("minX", row::number(minimum_x));
    mask.get("footprint").set("maxX", row::number(maximum_x));
    fixture_masks(document).elements().push_back(std::move(mask));
}

converted_folder write_plant_fixture(const old_map& source) {
    folder_budget budget;
    auto converted = convert_folder(source.map(), source.models(), budget, convert_work::write_only);
    REQUIRE(std::holds_alternative<converted_folder>(converted));
    return std::get<converted_folder>(std::move(converted));
}

struct plant_fixture {
    old_map old;
    converted_folder files;
    pages folder;

    plant_fixture(const row& document, const prefab_variant& variant,
                  std::shared_ptr<const verified_assets> models = {})
        : old(document.json(), variant.files, std::move(models)), files(write_plant_fixture(old)),
          folder(files.files, old.models()) {}
};

row plant_document(std::uint64_t seed, const prefab_variant& variant) {
    const auto sample = row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    return world(sample, seed, &variant).rows();
}

TEST_CASE("a distant mask support changes only the far home plants digest" *
          doctest::test_suite("map_random_contracts")) {
    const linked_prefabs prefabs;
    const auto* variant = prefabs.for_seed(19);
    REQUIRE(variant != nullptr);
    auto document = plant_document(19, *variant);
    place_fixture_owner(document, -72);
    add_fixture_mask(document, 66, 70);
    const plant_fixture before(document, *variant);
    fixture_masks(document).elements().back().get("support").set("surfaceId", row::text("exterior"));
    const plant_fixture after(document, *variant, before.old.models());

    CHECK(before.old.plant_window({-1, -1}) != after.old.plant_window({-1, -1}));
    const auto previous = before.folder.plant_window({-1, -1});
    const auto current = after.folder.plant_window({-1, -1});
    CHECK(previous.settings == current.settings);
    CHECK(previous.density == current.density);
    CHECK(previous.rows == current.rows);
    CHECK(previous.owner_solid == current.owner_solid);
    CHECK(previous.far_homes != current.far_homes);
}

TEST_CASE("a mask inside one square changes three neighbouring plant windows" *
          doctest::test_suite("map_random_contracts")) {
    const linked_prefabs prefabs;
    const auto* variant = prefabs.for_seed(11);
    REQUIRE(variant != nullptr);
    auto document = plant_document(11, *variant);
    const plant_fixture before(document, *variant);
    add_fixture_mask(document, 0, 1);
    const plant_fixture added(document, *variant, before.old.models());
    fixture_masks(document).elements().back().get("footprint").set("maxX", row::number(1.5));
    const plant_fixture changed(document, *variant, before.old.models());

    for (const auto place : {square{-1, -1}, square{-1, 0}, square{0, 0}}) {
        CAPTURE(place.x);
        CAPTURE(place.z);
        CHECK(before.old.plant_window(place) != added.old.plant_window(place));
        CHECK(added.old.plant_window(place) != changed.old.plant_window(place));
        const auto read = [&](const plant_fixture& fixture) { return fixture.folder.plant_window({place.x, place.z}); };
        const auto previous = read(before);
        const auto with_mask = read(added);
        const auto edited_mask = read(changed);
        CHECK(previous.rows == with_mask.rows);
        CHECK(with_mask.rows == edited_mask.rows);
        CHECK(previous.density != with_mask.density);
        CHECK(with_mask.density != edited_mask.density);
    }
}

TEST_CASE("an owner pose inside its square changes only the solid plant dependency" *
          doctest::test_suite("map_random_contracts")) {
    const linked_prefabs prefabs;
    const auto* variant = prefabs.for_seed(11);
    REQUIRE(variant != nullptr);
    auto document = plant_document(11, *variant);
    add_fixture_mask(document, 0, 1);
    const plant_fixture before(document, *variant);
    place_fixture_owner(document, 1.5);
    const plant_fixture after(document, *variant, before.old.models());

    CHECK(before.old.plant_window({-1, -1}) != after.old.plant_window({-1, -1}));
    const auto previous = before.folder.plant_window({-1, -1});
    const auto current = after.folder.plant_window({-1, -1});
    CHECK(previous.settings == current.settings);
    CHECK(previous.density == current.density);
    CHECK(previous.far_homes == current.far_homes);
    CHECK(previous.rows == current.rows);
    CHECK(previous.owner_solid != current.owner_solid);
}

} // namespace

} // namespace map_random
