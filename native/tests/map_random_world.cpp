#include "map_random_world.hpp"

#include "map_random_ground.hpp"
#include "map_random_mutations.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>

namespace map_random {

namespace {

row& named(row& array, std::string_view id, std::string_view key = "id") {
    auto at = std::ranges::find_if(array.elements(), [&](const auto& value) { return value.get(key).text() == id; });
    if (at == array.elements().end())
        throw std::logic_error("Missing fixture row " + std::string(id));
    return *at;
}

bool unpacked_name(std::string_view name) { return name.starts_with("b/") || name.starts_with("prefab/b/"); }

template <typename Name> void without_unpacked(row& array, Name name) {
    std::erase_if(array.elements(), [&](const auto& value) { return unpacked_name(name(value)); });
}

template <typename Name> void restore_unpacked(row& array, const row& materialized, Name name) {
    for (const auto& value : materialized.elements())
        if (unpacked_name(name(value)))
            array.elements().push_back(value);
}

template <typename Doc, typename Change> void unpacked_rows(Doc& document, Change change) {
    const auto id = [](const auto& value) { return value.get("id").text(); };
    change(document.get("placements"), id);
    change(document.get("surfaces"), id);
    change(document.get("surfacePatches"), [](const auto& value) { return value.get("key").get("surfaceId").text(); });
    change(document.get("nativeResourceTransforms"), [](const auto& value) { return value.get("ownerId").text(); });
    auto& intent = document.get("buildingIntent");
    for (const auto* name : {"lights", "markers", "roofLinks", "storeys", "roofs"})
        change(intent.get(name), id);
    auto& prefabs = document.get("prefabs");
    change(prefabs.get("attachments"), [](const auto& value) { return value.get("placementId").text(); });
    change(prefabs.get("transfers"), [](const auto& value) { return value.get("binding").get("worldId").text(); });
}

void reorder(row& document, random_bits& random) {
    for (const auto* key : {"placements", "spawns", "playerSpawns", "surfacePatches", "nativeResourceTransforms"})
        random.shuffle(document.get(key).elements());
    for (auto& patch : document.get("surfacePatches").elements())
        random.shuffle(patch.get("records").elements());
    auto& prefabs = document.get("prefabs");
    for (const auto* key : {"instances", "transfers", "attachments"})
        random.shuffle(prefabs.get(key).elements());
    for (auto& instance : prefabs.get("instances").elements()) {
        random.shuffle(instance.get("bindings").get("entries").elements());
        random.shuffle(instance.get("overrides").elements());
    }
    auto& intent = document.get("buildingIntent");
    for (const auto* key : {"lights", "markers", "roofLinks", "roofGroups", "storeys", "roofs"})
        random.shuffle(intent.get(key).elements());
}

} // namespace

world::world(const row& sample, std::uint64_t seed, const prefab_variant* models)
    : document_(sample), unpacked_(sample), random_(seed), seed_(seed),
      edit_count_(5 + static_cast<std::size_t>(random_.below(16))),
      occupied_border_(seed == 0       ? -2
                       : seed % 5 == 0 ? static_cast<int>((seed / 5) % 4)
                                       : -1) {
    const bool overlap = models != nullptr && !models->suppressed_support_digest.empty();
    const auto columns = overlap ? 3 : 2 + static_cast<int>(random_.below(2));
    const auto columns_begin = overlap ? -2 : -1;
    const auto columns_end = columns_begin + columns;
    const auto normal_rows = 2 + static_cast<int>(random_.below(2));
    const auto far_roof_group = seed % 8 == 6;
    const auto rows = far_roof_group ? 3 : normal_rows;
    for (int z = -1; z < rows - 1; ++z)
        for (int x = columns_begin; x < columns_end; ++x)
            squares_.push_back({x, z});
    auto& bounds = document_.get("bounds");
    const ground_rectangle extent{
        .min_x = 64 * columns_begin, .min_z = -64, .max_x = 64 * columns_end, .max_z = 64 * (rows - 1)};
    bounds.set("minX", row::integer(extent.min_x));
    bounds.set("minZ", row::integer(extent.min_z));
    bounds.set("maxX", row::integer(extent.max_x));
    bounds.set("maxZ", row::integer(extent.max_z));
    document_.get("playableBounds") = bounds;
    if (has_full_ground(seed))
        cover_every_square(document_, extent);
    else
        cover_exterior(document_, extent);

    const auto planned = planned_edits(seed_);
    random_edits_ = std::max(std::size_t{4}, edit_count_ - planned);
    edit_count_ = random_edits_ + planned;

    put_building_in_place();
    add_buildings();
    if (far_roof_group)
        spread_roof_group();
    if (seed == 79)
        document_.get("buildingIntent")
            .get("roofGroups")
            .elements()
            .push_back(
                row::read(R"({"id":"ground-rooms","rooms":[{"scope":"World","kind":"Record","id":"bath/pool"}]})"));
    if (models)
        use_models(*models);
    reserve_transferred_names();
    add_plant_links();
    if (seed % 8 == 0)
        add_editable_floor(document_);
    if (plant_edits()) {
        auto placement = row::read(R"({"id":"plant-mask-owner","kind":"item",
            "assetId":"item","x":1,"y":0,"z":-2,"yaw":0,"scale":1,"tags":[]})");
        if (seed % 16 == 3)
            placement.set("x", row::number(62.5));
        document_.get("placements").elements().push_back(std::move(placement));
    }
    document_.get("buildingIntent")
        .get("roofs")
        .elements()
        .push_back(row::read(R"({"scope":"World","kind":"Placement","id":"tower/roof"})"));
    place_cover();
    if (overlap) {
        auto& covers = document_.get("water").get("bodies").elements().front().get("covers").elements();
        covers.push_back(row::read(R"({"id":"atrium/room-support/room",
                                       "anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}})"));
    }
    if (has_far_outdoors(seed)) {
        part_outdoors(document_, seed % 2 == 0 ? far_record::chain : far_record::wall);
        follow_outdoors(document_);
    }
}

void world::put_building_in_place() {
    auto& building = named(prefabs().get("instances"), "b");
    building.set("removed", row::flag(false));
    building.set("unpacked", row::flag(false));
    unpacked_rows(document_, [](auto& array, const auto& name) { without_unpacked(array, name); });
}

void world::unpack() {
    std::vector<const row*> saved;
    unpacked_rows(unpacked_, [&](const auto& array, const auto&) { saved.push_back(&array); });
    auto source = saved.begin();
    unpacked_rows(document_, [&](auto& array, const auto& name) { restore_unpacked(array, **source++, name); });
    const auto& saved_buildings = unpacked_.get("prefabs").get("instances").elements();
    const auto building =
        std::ranges::find_if(saved_buildings, [](const row& value) { return value.get("id").text() == "b"; });
    if (building == saved_buildings.end())
        throw std::logic_error("Fixture needs the unpacked building");
    named(prefabs().get("instances"), "b") = *building;
    packed_ = false;
}

void world::add_buildings() {
    auto& instances = prefabs().get("instances");
    const auto model = named(instances, "tower");
    const auto count = 1 + random_.below(2);
    std::int64_t number = 117;
    for (std::uint64_t index = 0; index < count; ++index) {
        auto instance = model;
        const auto* id = index == 0 ? "a/b" : "a/%\"\xC3\xA9";
        added_.emplace_back(id);
        instance.set("id", row::text(id));
        auto& marker = instance.get("overrides").elements().front().get("value").get("value");
        marker.set("name", row::text(std::string("Entry ") + id));
        auto& position = instance.get("transform").get("position");
        position.set("x", row::integer(-64 + static_cast<int>(random_.below(7))));
        position.set("z", row::integer(index == 0 ? 10 : -40));
        for (auto& binding : instance.get("bindings").get("entries").elements()) {
            const auto world_id = std::string(id) + "/" + binding.get("child").get("key").text();
            binding.set("worldId", row::text(world_id));
            if (!binding.get("numericId").is_null())
                binding.set("numericId", row::text(std::to_string(++number)));
        }
        instances.elements().push_back(std::move(instance));
    }
    auto seat = row::read(R"({"id":"ground-item","kind":"item","x":0,"z":0,"yaw":0,"scale":1,
                             "tags":[],"assetId":"item","supportBinding":{"kind":"Surface","surfaceId":"exterior"}})");
    place_ground_seat(seat, squares_.front());
    seat.set("numericId", row::text(std::to_string(++number)));
    document_.get("placements").elements().push_back(std::move(seat));
    document_.set("numericIdHighWaterMark", row::text(std::to_string(number)));
}

void world::spread_roof_group() {
    auto& tower = named(prefabs().get("instances"), added_.front());
    auto& position = tower.get("transform").get("position");
    position.set("x", row::integer(8));
    position.set("z", row::integer(96));
    auto& group = named(document_.get("buildingIntent").get("roofGroups"), "shared-huts");
    auto room = row::read(R"({"scope":"World","kind":"Record","id":""})");
    room.set("id", row::text(added_.front() + "/room"));
    group.get("rooms").elements().push_back(std::move(room));
    tower.get("overrides").elements().push_back(row::read(R"({
        "type":"Replace","child":{"kind":"RoofLink","key":"roof-link"},
        "value":{"type":"RoofLink","key":{"kind":"RoofLink","key":"roof-link"},
            "value":{"id":"roof-link","roof":{"scope":"Local","kind":"Placement","id":"roof"},
                "rooms":[{"scope":"Local","kind":"Record","id":"room"},
                         {"scope":"Local","kind":"Record","id":"upper-room"}],
                "groups":[{"scope":"World","kind":"RoofGroup","id":"shared-huts"}],"aboveY":6},
            "localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},"references":[]}})"));
}

void world::use_models(const prefab_variant& models) {
    document_.get("nativeAssets").elements().front().set("sha256", row::text(models.manifest_digest));
    auto& instance = named(prefabs().get("instances"), added_.front());
    instance.set("resourceId", row::text(models.id));
    instance.set("resourceSha256", row::text(models.digest));
    if (models.map_floor_beam) {
        beam_ = true;
        document_.get("placements")
            .elements()
            .push_back(row::read(R"({"id":"beam-stand","kind":"deck","x":-60,"z":8,"y":0,"yaw":0,"scale":1,
                          "tags":[],"assetId":"beam-deck"})"));
        auto pose = document_.get("nativeResourceTransforms").elements().front();
        pose.set("kind", row::text("Surface"));
        pose.set("ownerId", row::text("cave-floor"));
        pose.set("transform", row::read(R"({"x":0,"y":0,"z":0,"yawRadians":0,"scale":1})"));
        document_.get("nativeResourceTransforms").elements().push_back(std::move(pose));
    }
    if (models.suppressed_support_digest.empty())
        return;
    auto& position = instance.get("transform").get("position");
    position.set("x", row::integer(8));
    position.set("z", row::integer(10));
    auto& placements = document_.get("placements").elements();
    placements.push_back(row::read(R"({"id":"stage","kind":"deck","x":-2,"y":0,"z":-4,"yaw":0,
                                      "scale":1,"tags":[],"assetId":"shadow-deck"})"));
    placements.push_back(row::read(R"({"id":"stage/alias","kind":"deck","x":-60,"y":0,"z":-4,"yaw":0,
                                      "scale":1,"tags":[],"assetId":"deck"})"));
    placements.push_back(row::read(R"({"id":"atrium","kind":"deck","x":-62,"y":0,"z":10,"yaw":0,
                                      "scale":1,"tags":[],"assetId":"room-deck"})"));
    auto attachment = row::read(R"({"placementId":"stage","resourceId":"alias","resourceSha256":"",
                                     "kind":"Support","children":[],"retired":true})");
    attachment.set("resourceSha256", row::text(models.suppressed_support_digest));
    prefabs().get("attachments").elements().push_back(std::move(attachment));
}

edit_kind world::move_occupied_building() {
    const auto& square = squares_[static_cast<std::size_t>(random_.below(squares_.size()))];
    auto dx = 64 * square.x + static_cast<int>(random_.below(8));
    auto dz = 64 * square.z + static_cast<int>(random_.below(8));
    auto operation = edit_kind::move_occupied;
    if (occupied_border_ >= 0) {
        constexpr std::array offsets{map_random::square{-4, 0}, map_random::square{-2, 0}, map_random::square{0, 3},
                                     map_random::square{0, 5}};
        constexpr std::array labels{edit_kind::seat_west, edit_kind::seat_east, edit_kind::seat_south,
                                    edit_kind::seat_north};
        const auto index = static_cast<std::size_t>(occupied_border_);
        dx = offsets[index].x;
        dz = offsets[index].z;
        operation = labels[index];
    } else if (occupied_border_ != -2) {
        dx += 8;
        dz += 8;
    }
    occupied_border_ = -1;
    const auto move = [&](row& position, std::array<double, 2> original) {
        const auto [x, z] = original;
        position.set("x", row::number(x + dx));
        position.set("z", row::number(z + dz));
    };
    move(named(prefabs().get("instances"), "a").get("transform").get("position"), {2.25, -3.125});
    move(named(document_.get("placements"), "crate"), {3, -4.25});
    move(named(document_.get("buildingIntent").get("markers"), "hearth").get("position"), {3.25, -4});
    return operation;
}

void world::reserve_transferred_names() {
    auto& transfers = prefabs().get("transfers").elements();
    const auto sample = row::read(R"({"instanceId":"a","binding":{"child":{"kind":"Surface","key":"retired"},
                                      "worldId":"retired","numericId":null,"removed":false},"retired":true})");
    const auto count = 2 + random_.below(4);
    for (std::uint64_t index = 0; index < count; ++index) {
        auto transfer = sample;
        auto& binding = transfer.get("binding");
        const auto key = "retired/" + std::to_string(index);
        binding.get("child").set("key", row::text(key));
        binding.set("worldId", row::text("a/" + key));
        transfers.push_back(std::move(transfer));
    }
}

void world::add_plant_links() {
    auto& layer = document_.get("foliage").get("layers").elements().front();
    auto& supports = layer.get("ownerSupports").elements();
    auto& masks = layer.get("exceptionMasks").elements();
    supports.push_back(row::read(R"({"owner":{"scope":"World","kind":"Placement","id":"crate"},
                                    "support":{"kind":"Surface","surfaceId":"ledge"}})"));
    masks.push_back(row::read(R"({"id":"roof-mask","owner":{"scope":"World","kind":"Placement","id":"a/roof"},
                                 "support":{"kind":"Surface","surfaceId":"ledge"},"kind":"RoofAbove",
                                 "footprint":{"minX":-3,"minZ":-3,"maxX":-2,"maxZ":-2}})"));
}

void world::retire_marker() {
    auto& markers = document_.get("buildingIntent").get("markers").elements();
    std::erase_if(markers, [](const row& marker) { return marker.get("id").text() == "b/entry"; });
    auto& poses = document_.get("nativeResourceTransforms").elements();
    std::erase_if(poses, [](const row& pose) { return pose.get("ownerId").text() == "b/entry"; });
    for (auto& transfer : prefabs().get("transfers").elements())
        if (transfer.get("binding").get("worldId").text() == "b/entry")
            transfer.set("retired", row::flag(true));
    can_retire_marker_ = false;
}

void world::retire_light() {
    for (auto& attachment : prefabs().get("attachments").elements()) {
        if (attachment.get("kind").text() != "Light")
            continue;
        attachment.set("retired", row::flag(true));
        const auto id = attachment.get("children").elements().front().get("worldId").text();
        for (auto& transfer : prefabs().get("transfers").elements())
            if (transfer.get("binding").get("worldId").text() == id)
                transfer.set("retired", row::flag(true));
        std::erase_if(document_.get("buildingIntent").get("lights").elements(),
                      [&](const row& light) { return light.get("id").text() == id; });
        std::erase_if(document_.get("nativeResourceTransforms").elements(),
                      [&](const row& pose) { return pose.get("ownerId").text() == id; });
    }
    can_retire_light_ = false;
}

void world::place_cover() {
    auto& water = document_.get("water").get("bodies").elements().front();
    auto& covers = water.get("covers").elements();
    auto cover = covers.front();
    cover.set("id", row::text(added_.front() + "/upper-room"));
    const auto anchor = random_.below(4);
    const auto floor = anchor == 0 ? added_.front() + "/upper-floor" : anchor == 1 ? "exterior" : "ledge";
    cover.get("anchor").set("surfaceId", row::text(floor));
    cover.get("anchor").set("slotX", row::text(anchor == 3 ? "-1" : "0"));
    if (covers.size() == 1)
        covers.push_back(std::move(cover));
    else
        covers[1] = std::move(cover);
}

void world::place_ground_seat(row& placement, square target) {
    placement.set("x", row::integer(64 * target.x + 24));
    placement.set("z", row::integer(64 * target.z + 24));
}

std::string world::permuted_document(std::uint64_t seed) const {
    auto copy = document_;
    random_bits permutation(seed);
    reorder(copy, permutation);
    return copy.json();
}

map_edit world::edit() {
    auto made = next_edit();
    if (has_far_outdoors(seed_))
        follow_outdoors(document_);
    return made;
}

map_edit world::next_edit() {
    const auto step = edits_applied_++;
    if (step >= random_edits_)
        return planned_edit(document_, seed_, step - random_edits_);

    std::vector<unsigned> available{0, 1, 2, 4, 5, 6, 7, 11};
    if (can_remove_)
        available.push_back(3);
    if (packed_)
        available.push_back(8);
    else {
        if (can_retire_marker_)
            available.push_back(9);
        if (can_retire_light_)
            available.push_back(10);
    }
    const auto choice = available[static_cast<std::size_t>(random_.below(available.size()))];
    switch (choice) {
    case 0: {
        if (beam_) {
            auto& placement = named(document_.get("placements"), "beam-stand");
            placement.set("x", row::integer(-60 + static_cast<int>(random_.below(20))));
            placement.set("z", row::integer(8 + static_cast<int>(random_.below(12))));
            return describe(edit_kind::move_beam);
        }
        const auto& target = added_[static_cast<std::size_t>(random_.below(added_.size()))];
        auto& position = named(prefabs().get("instances"), target).get("transform").get("position");
        const auto& square = squares_[static_cast<std::size_t>(random_.below(squares_.size()))];
        const auto offset = target == added_.front() ? 32 : 48;
        position.set("x", row::integer(64 * square.x + offset + static_cast<int>(random_.below(8))));
        position.set("z", row::integer(64 * square.z + offset + static_cast<int>(random_.below(8))));
        return describe(edit_kind::move_building, target);
    }
    case 1:
        named(prefabs().get("instances"), added_.front())
            .get("transform")
            .set("yawRadians", row::integer(1 + static_cast<int>(random_.below(5))));
        return describe(edit_kind::turn_building, added_.front());
    case 2:
        named(document_.get("buildingIntent").get("markers"), "hearth")
            .set("name", row::text("Sign " + std::to_string(random_.below(999))));
        return describe(edit_kind::rename_marker);
    case 3: {
        auto& instance = named(prefabs().get("instances"), "tower");
        instance.set("removed", row::flag(true));
        for (auto& reservation : instance.get("bindings").get("entries").elements())
            reservation.set("removed", row::flag(true));
        can_remove_ = false;
        return describe(edit_kind::remove_tower);
    }
    case 4: {
        if (beam_) {
            auto& placement = named(document_.get("placements"), "beam-stand");
            placement.set("assetId", row::text(placement.get("assetId").text() == "beam-deck" ? "item" : "beam-deck"));
            return describe(edit_kind::replace_beam_model);
        }
        if (added_.size() > 1) {
            auto& changes = named(prefabs().get("instances"), added_.back()).get("overrides").elements();
            const auto change = std::ranges::find_if(changes, [](const auto& value) {
                return value.get("type").text() == "Placement" && value.get("child").get("key").text() == "item";
            });
            if (change == changes.end())
                throw std::logic_error("Missing fixture placement override");
            change->set("assetId", row::text(change->get("assetId").text() == "roof" ? "item" : "roof"));
            return describe(edit_kind::replace_child, added_.back());
        }
        auto& placement = named(document_.get("placements"), "post");
        placement.set("assetId", row::text(placement.get("assetId").text() == "deck" ? "item" : "deck"));
        return describe(edit_kind::replace_placement_model);
    }
    case 5:
        place_cover();
        return describe(edit_kind::move_cover);
    case 6: {
        auto& patches = document_.get("surfacePatches").elements();
        const auto floor = std::ranges::find_if(
            patches, [](const auto& patch) { return patch.get("key").get("surfaceId").text() == "cave-floor"; });
        auto& chain = named(floor->get("records"), "village-cave-east-lower");
        for (auto& point : chain.get("vertices").elements())
            point.set("heightUnits", row::integer(-500 + static_cast<int>(random_.below(15))));
        renew_digest(document_, "cave-floor");
        return describe(edit_kind::move_chain);
    }
    case 7: {
        if (beam_) {
            auto& transform =
                named(document_.get("nativeResourceTransforms"), "cave-floor", "ownerId").get("transform");
            auto height = static_cast<int>(random_.below(2));
            if (transform.get("y").json() == std::to_string(height))
                height = 1 - height;
            transform.set("y", row::integer(height));
            return describe(edit_kind::move_floor);
        }
        const auto& target = squares_[static_cast<std::size_t>(random_.below(squares_.size()))];
        place_ground_seat(named(document_.get("placements"), "ground-item"), target);
        return describe(edit_kind::move_ground_seat);
    }
    case 8:
        unpack();
        return describe(edit_kind::unpack);
    case 9:
        retire_marker();
        return describe(edit_kind::retire_marker);
    case 10:
        retire_light();
        return describe(edit_kind::retire_light);
    case 11:
        return describe(move_occupied_building());
    default:
        throw std::logic_error("Unknown random map edit");
    }
}

} // namespace map_random
