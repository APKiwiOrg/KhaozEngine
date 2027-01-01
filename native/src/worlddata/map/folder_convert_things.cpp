#include "folder_convert_rows.hpp"

#include "building_intent.hpp"
#include "folder_areas.hpp"
#include "folder_pieces.hpp"
#include "foliage.hpp"
#include "ground_lattice.hpp"
#include "prefab_set.hpp"
#include "resource_pose.hpp"
#include "typed_value.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <limits>
#include <set>
#include <string_view>

namespace khaoz::worlddata::map::conversion {
namespace {

float single(const fp::FpScope& scope, std::string_view text) {
    const value_reading reading{scope, {}};
    return binary32_of(reading, json_value::document(text));
}

posed_point moved(const fp::FpScope& scope, const std::optional<effective_transform>& transform, posed_point point,
                  std::string_view kind, std::string_view name) {
    const auto placed = place_point(scope, transform, point);
    if (const auto* stands = std::get_if<posed_point>(&placed))
        return *stands;
    refuse(convert_fault::square_out_of_range, kind, name);
}

std::int64_t exact_square(exact_value point) noexcept { return floor_slot(point.floor()); }

square_place water_square(const fp::FpScope& scope, const water_body& body,
                          const std::optional<effective_transform>& transform) {
    const auto points = points_of(body.domain, transform);
    const ground_frame frame{points.frame};
    double min_x = std::numeric_limits<double>::infinity(), min_z = min_x;
    auto exact_x = std::numeric_limits<std::int64_t>::max(), exact_z = exact_x;
    for (const auto point : points.points) {
        exact_xz world;
        if (frame_world(frame, point, world) != exact_status::ok)
            refuse(convert_fault::square_out_of_range, "water", body.id);
        if (transform) {
            const auto stands =
                moved(scope, transform, {world.x.to_double(scope), 0, world.z.to_double(scope)}, "water", body.id);
            min_x = std::min(min_x, stands.x);
            min_z = std::min(min_z, stands.z);
        } else {
            exact_x = std::min(exact_x, exact_square(world.x));
            exact_z = std::min(exact_z, exact_square(world.z));
        }
    }
    if (!transform && !points.points.empty()) {
        min_x = static_cast<double>(exact_x) * square_metres;
        min_z = static_cast<double>(exact_z) * square_metres;
    }
    return square_at(min_x, min_z, "water", body.id);
}

} // namespace

square_place rows::position_of(const canonical_object& position, std::string_view kind,
                               std::string_view subject) const {
    return square_at(single(scope, position.at("x")), single(scope, position.at("z")), kind, subject);
}

square_place rows::moved_position(const canonical_object& position, std::string_view kind,
                                  std::string_view subject) const {
    const auto transform = pose(kind, canonical_decoded(subject));
    const auto coordinate = [&](std::string_view axis) { return double{single(scope, position.at(axis))}; };
    const auto stands = moved(scope, transform, {coordinate("x"), coordinate("y"), coordinate("z")}, kind, subject);
    return square_at(stands.x, stands.z, kind, subject);
}

void rows::add_prefabs() {
    if (prefabs_.empty())
        return;
    const canonical_object set(prefabs_);
    for (const auto row : items(set.at("instances"))) {
        const canonical_object instance(row);
        const auto id = instance.at("id");
        const auto square = position_of(canonical_object(field(instance.at("transform"), "position")), "instance", id);
        add_home(R"("Instance")", id, square);
        put(thing_list::instance, row, square);
        for (const auto text : items(field(instance.at("bindings"), "entries"))) {
            const canonical_object binding(text);
            const auto kind = field(binding.at("child"), "kind");
            bound_homes_.try_emplace(name_key{kind, binding.at("worldId")}, square);
        }
    }
    for (const auto row : items(set.at("transfers"))) {
        // It only keeps a name and a number, also when nobody has its building.
        const named building{R"("Instance")", field(row, "instanceId")};
        const auto square = find_home(building).value_or(square_place{});
        put(thing_list::transfer, row, square);
        const canonical_object transfer(row), binding(transfer.at("binding"));
        if (transfer.is_true("retired") && field(binding.at("child"), "kind") == R"("Placement")")
            gone_.try_emplace(binding.at("worldId"), square);
    }
    for (const auto row : items(set.find("attachments").value_or(""))) {
        const canonical_object attachment(row);
        const auto id = attachment.at("placementId");
        const named object{R"("Placement")", id};
        // A retired one can outlive its object, and then it has no place of its own.
        const auto square = attachment.is_true("retired") ? find_home(object).value_or(square_place{})
                                                          : home(object, {"attachment", id});
        put(thing_list::attachment, attachment_row(row), square);
    }
}

void rows::add_intent() {
    if (intent_.empty())
        return;
    const canonical_object intent(intent_);
    for (const auto row : items(intent.at("markers"))) {
        const canonical_object marker(row);
        const auto id = marker.at("id");
        const auto square = moved_position(canonical_object(marker.at("position")), "Marker", id);
        add_home(R"("Marker")", id, square);
        put(thing_list::marker, row, square);
    }
    for (const auto row : items(intent.find("storeys").value_or(""))) {
        const canonical_object storey(row);
        const auto id = storey.at("id");
        const auto instance = storey.at("instanceId");
        const auto prism = storeys_.find(id);
        const auto square = prism != storeys_.end() ? prism->second
                            : instance != "null"    ? home({R"("Instance")", instance}, {"storey", id})
                                                    : square_place{};
        add_home(R"("Storey")", id, square);
        put(thing_list::storey, row, square);
    }
    for (const auto row : items(intent.at("roofGroups"))) {
        const canonical_object group(row);
        const auto id = group.at("id");
        const auto rooms = items(group.at("rooms"));
        const auto square =
            rooms.empty() ? square_place{} : home_of(canonical_object(rooms.front()), {"roofGroup", id});
        add_home(R"("RoofGroup")", id, square);
        put(thing_list::roof_group, row, square);
    }
    for (const auto row : items(intent.at("roofLinks"))) {
        const canonical_object link(row);
        const auto id = link.at("id");
        const auto square = home_of(canonical_object(link.at("roof")), {"roofLink", id});
        add_home(R"("RoofLink")", id, square);
        put(thing_list::roof_link, row, square);
    }
    for (const auto row : items(intent.at("lights"))) {
        const canonical_object light(row);
        const auto id = light.at("id"), owner = light.at("owner");
        const auto square = owner == "null" ? moved_position(canonical_object(light.at("position")), "Light", id)
                                            : home_of(canonical_object(owner), {"light", id});
        add_home(R"("Light")", id, square);
        put(thing_list::light, row, square);
    }
    for (const auto row : items(intent.find("roofs").value_or(""))) {
        const canonical_object roof(row);
        const auto id = roof.at("id");
        // Format 9 keeps the row of an object that is gone, as long as something keeps the name.
        const auto gone = gone_.find(id);
        put(thing_list::roof, row,
            gone != gone_.end() && !find_home({roof.at("kind"), id}) ? gone->second : home_of(roof, {"roof", id}));
    }
}

void rows::add_water() {
    const auto* water = root.water();
    if (water == nullptr)
        return;
    std::pmr::set<std::string_view> media(&memory);
    for (const auto& medium : water->media())
        if (!media.insert(medium.key).second)
            refuse(convert_fault::duplicate_name, "water medium", medium.key);
    for (const auto& body : water->bodies()) {
        std::size_t size = 0;
        std::string scratch;
        form_writer counter(scope, scratch, size);
        write_water_body(counter, body);
        counter.flush();
        if (size > max_water_row_bytes)
            refuse(convert_fault::over_limit, "water", body.id);
        if (!counter.finite())
            refuse(convert_fault::unreadable_source, "water", body.id);
        const budget_room wire(budget, size + 32);
        const auto row = keep(text_of(scope, [&](form_writer& out) { write_water_body(out, body); }, size));
        auto point_count = 4 * body.domain.rects.size();
        for (const auto& ring : body.domain.rings)
            point_count += ring.size();
        const budget_room points_room(budget, 3 * point_count * sizeof(lattice_address));
        const auto square = water_square(scope, body, pose("WaterBody", body.id));
        add_home(R"("WaterBody")", field(row, "id"), square);
        put(thing_list::water, row, square);
    }
}

void rows::add_areas() {
    std::int64_t order = 0;
    for (auto row : items(root_member("regions"))) {
        const canonical_object area(row);
        const auto name = area.find("name").value_or(std::string_view());
        if (name.empty())
            refuse(convert_fault::unreadable_source, "area", "regions[" + std::to_string(order) + "]");
        const auto needed = [&](const canonical_object& from, std::string_view member) {
            if (const auto value = from.find(member))
                return *value;
            refuse(convert_fault::unreadable_source, "area", name);
        };
        if (!area.find("tags"))
            row = with_no_tags(row);
        const canonical_object shape(needed(area, "shape"));
        const auto kind = needed(shape, "type");
        const auto number = [&](std::string_view member) {
            return static_cast<double>(single(scope, needed(shape, member)));
        };
        auto x = std::numeric_limits<double>::infinity(), z = x;
        if (kind == R"("disc")") {
            x = number("centerX") - number("radius");
            z = number("centerZ") - number("radius");
        } else if (kind == R"("rect")") {
            x = std::min(number("minX"), number("maxX"));
            z = std::min(number("minZ"), number("maxZ"));
        } else {
            for (const auto vertex : items(needed(shape, "points"))) {
                std::array<std::string_view, 2> coordinates{};
                if (canonical_cells(vertex, coordinates) != coordinates.size())
                    refuse(convert_fault::unreadable_source, "area", name);
                x = std::min(x, static_cast<double>(single(scope, coordinates[0])));
                z = std::min(z, static_cast<double>(single(scope, coordinates[1])));
            }
        }
        put(thing_list::area, prefix(row, {"order", order++}), square_at(x, z, "area", name));
    }
}

bool rows::settings_surface_owner(const canonical_object& owner) const {
    if (owner.at("scope") != R"("World")" || owner.at("kind") != R"("Surface")")
        return false;
    const auto id = canonical_decoded(owner.at("id"));
    return frames_.contains(id) && !floors_.contains(id);
}

std::pmr::vector<std::string_view> rows::settings_owners(const canonical_object& layer) {
    auto owners = items(layer.at("ownerSupports"));
    const auto owner = [](std::string_view row) { return field(field(row, "owner"), "id"); };
    const auto leave = std::ranges::remove_if(
        owners, [&](std::string_view row) { return !settings_surface_owner(canonical_object(field(row, "owner"))); });
    owners.erase(leave.begin(), leave.end());
    std::ranges::sort(
        owners, [](std::string_view first, std::string_view last) { return canonical_order(first, last) < 0; }, owner);
    return owners;
}

void rows::add_foliage() {
    if (foliage_.empty())
        return;
    std::pmr::set<std::string_view> layers(&memory);
    std::int64_t number = 0;
    for (const auto row : items(field(foliage_, "layers"))) {
        const canonical_object layer(row);
        const auto layer_id = layer.at("id");
        if (!layers.insert(layer_id).second)
            refuse(convert_fault::duplicate_name, "layer", canonical_decoded(layer_id));
        ++number;
        for (const auto owner : items(layer.at("ownerSupports"))) {
            const auto ref = field(owner, "owner");
            if (!settings_surface_owner(canonical_object(ref)))
                put(thing_list::plant_owner, prefix(owner, {"layer", number}),
                    home_of(canonical_object(ref), {"plantOwner", field(ref, "id")}));
        }
        std::pmr::set<std::string_view> masks(&memory);
        for (const auto mask : items(layer.at("exceptionMasks"))) {
            const canonical_object fields(mask);
            const auto id = fields.at("id");
            if (!masks.insert(id).second)
                refuse(convert_fault::duplicate_name, "plant mask", canonical_decoded(id));
            const canonical_object owner(fields.at("owner"));
            square_place home{};
            if (settings_surface_owner(owner)) {
                const canonical_object footprint(fields.at("footprint"));
                home = square_at(single(scope, footprint.at("minX")), single(scope, footprint.at("minZ")), "plant mask",
                                 canonical_decoded(id));
            } else {
                home = home_of(owner, {"plantMask", id});
            }
            put(thing_list::plant_mask, prefix(mask, {"layer", number}), home);
        }
    }
}

void rows::route_things() {
    prefabs_ = block("prefabs", root.prefabs());
    intent_ = block("buildingIntent", root.building_intent());
    foliage_ = block("foliage", root.foliage());
    add_prefabs();
    add_water();
    add_intent();
    const auto transformations = block("nativeResourceTransforms", root.resource_transforms());
    for (const auto row : items(transformations)) {
        const canonical_object transform(row);
        const auto kind = transform.at("kind"), owner = transform.at("ownerId");
        auto square = find_home({kind, owner});
        // It moves nothing without its owner, so it lies where it would put it.
        if (const auto* rests = transform_of(inside(kind), canonical_decoded(owner)); rests != nullptr && !square)
            square = square_at(rests->pose.x, rests->pose.z, "transform", owner);
        put(thing_list::transform, transform_row(row), square.value_or(square_place{}));
    }
    add_areas();
    add_foliage();
    order_things();
}

} // namespace khaoz::worlddata::map::conversion
