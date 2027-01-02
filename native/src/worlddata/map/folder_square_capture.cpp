#include "folder_square_capture.hpp"

#include "answer_errors.hpp"
#include "building_intent.hpp"
#include "filled.hpp"
#include "map_tile_content.hpp"
#include "map_tile_validation.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_foliage_capture.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <set>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// The lists out of which owners are made.
constexpr std::array owned_lists{thing_list::placement,  thing_list::instance, thing_list::light,
                                 thing_list::marker,     thing_list::roof,     thing_list::roof_link,
                                 thing_list::roof_group, thing_list::water};

/// The lists that say where plants may not grow.
constexpr std::array plant_lists{thing_list::plant_owner, thing_list::plant_mask};
/// What one clearance rule takes in the index that finds it by its model.
constexpr std::uint64_t rule_bytes = 512;
constexpr effective_transform standing{0, 0, 0, 0, 1};

bool is_settings_floor(const folder_scene_rows& ground, std::string_view id) noexcept {
    return std::ranges::binary_search(ground.settings_floors(), id, ordinal_less{},
                                      [](const map_surface& floor) { return floor.ground.id; });
}

/// The budget of the window counts, and the limits of a whole map have nothing to stop in one square.
constexpr scene_scan_limits one_square{.tiles = std::numeric_limits<std::int32_t>::max(),
                                       .metadata_rows = std::numeric_limits<std::int32_t>::max(),
                                       .memberships = std::numeric_limits<std::int32_t>::max(),
                                       .memberships_per_resource = std::numeric_limits<std::int32_t>::max(),
                                       .scanned_bytes = std::numeric_limits<std::int64_t>::max(),
                                       .metadata_bytes = std::numeric_limits<std::int64_t>::max()};

std::uint64_t text_of(std::span<const std::string_view> rows) noexcept {
    std::uint64_t text = 0;
    for (const auto row : rows)
        text += row.size() + 1;
    return text;
}

/// What the tables of a square take for one thing and for one owner, beside the text of its row.
constexpr std::uint64_t table_node = 64;
constexpr std::uint64_t digest_text = 80;
constexpr std::uint64_t thing_bytes =
    sizeof(scene_owners::row_map::value_type) + sizeof(scene_owners::pose_map::value_type) +
    3 * (sizeof(std::string) + sizeof(scene_dependency_key)) + 6 * table_node + digest_text;
constexpr std::uint64_t owner_bytes = sizeof(scene_owners::owner_map::value_type) + 2 * table_node;

/// Pays out of the budget of a window for everything that the capture of one square keeps.
class square_payer final : public scene_scan_payer {
  public:
    explicit square_payer(folder_budget& budget) noexcept : budget_(budget) {}

    bool pay(std::uint64_t bytes, bool is_thing) noexcept override {
        const auto all = bytes + (is_thing ? thing_bytes : 0);
        if (is_empty_ || !budget_.charge(all)) {
            is_empty_ = true;
            return false;
        }
        paid_ += all;
        return true;
    }
    /// An owner is no row of the capture.
    void pay_owners(std::size_t count) {
        if (!pay(count * owner_bytes, false))
            throw budget_exceeded{};
    }
    [[nodiscard]] bool is_empty() const noexcept { return is_empty_; }
    [[nodiscard]] std::uint64_t paid() const noexcept { return paid_; }

  private:
    folder_budget& budget_;
    std::uint64_t paid_ = 0;
    bool is_empty_ = false;
};

} // namespace

bool folder_square_capture::has_owners(const things_piece& things) noexcept {
    const auto any = [&](thing_list list) { return !things.of(list).empty(); };
    return std::ranges::any_of(owned_lists, any) || std::ranges::any_of(plant_lists, any);
}

const foliage_rule_index* folder_square_capture::rules() {
    const auto* foliage = root_->foliage();
    if (foliage == nullptr)
        return nullptr;
    if (!rules_) {
        std::uint64_t bytes = 0;
        for (const auto& layer : foliage->layers)
            bytes += layer.rules.size() * rule_bytes;
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
        rules_.emplace(*foliage);
    }
    return &*rules_;
}

void folder_square_capture::read_plants(const things_piece& things, square_owners& part) {
    const auto* foliage = root_->foliage();
    if (foliage == nullptr)
        return;
    std::uint64_t bytes = sizeof(foliage::block) + foliage->layers.size() * sizeof(foliage::layer);
    for (const auto list : plant_lists)
        bytes += ground_.form().plant_bytes(things.of(list));
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    part.bytes += bytes;
    part.plant_rows = std::make_unique<foliage::block>(false);
    auto& layers = part.plant_rows->layers;
    layers.resize(foliage->layers.size());
    for (std::size_t at = 0; at < layers.size(); ++at) {
        layers[at].id = foliage->layers[at].id;
        layers[at].door_clearance = foliage->layers[at].door_clearance;
    }
    for (const auto list : plant_lists)
        for (auto& [number, block] : ground_.form().read_plants(list, things.of(list))) {
            const auto place = chunks_.place_of(number);
            const auto& read = dynamic_cast<const foliage::block&>(*block).layers.front();
            auto& layer = layers.at(place.value_or(layers.size()));
            layer.masks.insert(layer.masks.end(), read.masks.begin(), read.masks.end());
            layer.owners.insert(layer.owners.end(), read.owners.begin(), read.owners.end());
            part.blocks.push_back(std::move(block));
        }
    const fp::FpScope scope;
    for (std::size_t at = 0; at < layers.size(); ++at)
        for (const auto& mask : layers[at].masks) {
            if (mask.owner.kind != foliage::child_kind::surface || !is_settings_floor(ground_, mask.owner.id))
                continue;
            const auto door =
                mask.kind == foliage::clearance_kind::door ? std::optional(layers[at].door_clearance) : std::nullopt;
            part.lone_masks.push_back({&mask, at, foliage_proxy(scope, standing, mask.footprint, door)});
        }
}

void folder_square_capture::add_grounds(square_place square, square_owners& part, scene_foliage_capture& plants) {
    const auto* here = ground_.ground(square);
    if (here == nullptr || !part.plant_rows)
        return;
    // The charge for the text of these rows is far above what this list takes.
    std::set<scene_dependency_key, scene_key_less> named;
    for (const auto& layer : part.plant_rows->layers) {
        for (const auto& mask : layer.masks)
            named.insert(foliage_owner_key(mask.owner));
        for (const auto& owner : layer.owners)
            named.insert(foliage_owner_key(owner.owner));
    }
    const auto add = [&](scene_dependency_key key) {
        const auto* moved = transform_in(*here, key);
        plants.add_native(key, moved != nullptr ? moved->pose : standing);
    };
    for (const auto& floor : here->floors)
        if (const scene_dependency_key key{"Surface", floor.ground.id}; named.contains(key))
            add(key);
    for (const auto& patch : here->patches)
        for (const auto& record : patch->patch.data().records)
            if (const scene_dependency_key key{"Record", record.id}; named.contains(key))
                add(key);
}

folder_buildings& folder_square_capture::buildings() {
    if (!buildings_)
        buildings_ = std::make_unique<folder_buildings>(assets_);
    return *buildings_;
}

void folder_square_capture::know_layout(const prefab_instance& instance, square_owners& part) {
    const auto known = std::ranges::lower_bound(known_layouts_, instance.resource_id, ordinal_less{});
    if (known != known_layouts_.end() && *known == instance.resource_id)
        return;
    const auto* resource = assets_->graph().find_resource(instance.resource_id);
    if (resource == nullptr)
        return;
    const auto bytes = buildings().building_room(instance);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    part.bytes += bytes;
    known_layouts_.insert(known, resource->declaration().reference.id);
}

void folder_square_capture::add_objects(const loaded_square& square, scene_owner_capture& capture) {
    const auto rows = filled(square.things).of(thing_list::placement);
    if (rows.empty())
        return;
    const budget_room rows_room(budget_, row_form::typed_bytes(text_of(rows)));
    std::string text(R"({"placements":)");
    for (const auto row : rows)
        text.append(row.data() == rows.front().data() ? "[" : ",").append(row);
    text.append(R"(],"spawns":[],"playerSpawns":[],"sculpt":[]})");
    const auto read = parse_map_tile(text, {square.place.x, square.place.z}, "map folder", "things");
    if (const auto* refused = std::get_if<refusal>(&read))
        reject(*refused);
    const auto& lists = std::get<map_tile_content>(read).lists;
    const map_tile_grid grid{root_->tile_size(), root_->sculpt_cell_size()};
    if (!lists.placements)
        reject(refusal(reason::prefab_state_unreadable));
    for (const auto& placed : *lists.placements) {
        if (!placed)
            reject(refusal(reason::prefab_state_unreadable));
        auto object = effective_placement(lists, *placed);
        const auto tile = grid.coord_of(object.x, object.z);
        const budget_room model(budget_, buildings().model_room(object));
        capture.add_placement(std::move(object), tile);
    }
}

std::unique_ptr<square_owners> folder_square_capture::capture(const loaded_square& square) {
    const auto take = [&](std::uint64_t bytes) {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
    };
    constexpr std::uint64_t own_bytes = sizeof(square_owners) + 3 * sizeof(std::unique_ptr<square_owners>) +
                                        owned_lists.size() * sizeof(std::unique_ptr<const root_block>);
    take(own_bytes);
    auto part = std::make_unique<square_owners>();
    part->place = square.place;
    part->bytes = own_bytes;
    part->blocks.reserve(owned_lists.size());
    const auto block = [&]<typename Block>(thing_list list, std::type_identity<Block>) -> const Block* {
        const auto rows = square.things->of(list);
        if (rows.empty())
            return nullptr;
        const auto bytes = row_form::typed_bytes(text_of(rows));
        take(bytes);
        part->bytes += bytes;
        return &dynamic_cast<const Block&>(*part->blocks.emplace_back(ground_.form().read(list, rows)));
    };
    constexpr std::type_identity<prefab_set_block> prefabs;
    constexpr std::type_identity<building_intent_block> intent;
    scene_owner_lists lists;
    // The numbers of a folder are counted in each region, and whoever loads a square checks them.
    lists.high_water = std::numeric_limits<std::int64_t>::max();
    if (const auto* here = ground_.ground(square.place); here != nullptr && here->transforms)
        lists.transforms = dynamic_cast<const resource_transforms_block&>(*here->transforms).rows();
    if (const auto* rows = block(thing_list::instance, prefabs))
        lists.instances = rows->data().instances;
    if (const auto* rows = block(thing_list::attachment, prefabs))
        lists.attachments = rows->data().attachments;
    if (const auto* rows = block(thing_list::light, intent))
        lists.lights = rows->data().lights;
    if (const auto* rows = block(thing_list::marker, intent))
        lists.markers = rows->data().markers;
    if (const auto* rows = block(thing_list::roof, intent))
        lists.roofs = rows->data().roofs;
    if (const auto* rows = block(thing_list::roof_link, intent))
        lists.roof_links = rows->data().roof_links;
    if (const auto* rows = block(thing_list::roof_group, intent))
        lists.roof_groups = rows->data().roof_groups;
    if (const auto* rows = block(thing_list::water, std::type_identity<water_block>()))
        lists.water_bodies = rows->bodies();
    if (const auto* water = root_->water())
        lists.water_media = water->media();
    if (!layouts_)
        layouts_ = scene_value(make_effective_layout_cache(assets_));

    const scene_observer nobody;
    square_payer payer(budget_);
    scene_scan scan(one_square, &payer);
    read_plants(filled(square.things), *part);
    scene_foliage_capture plants(part->plant_rows.get(), assets_->graph(), part->made, scan, part->plants,
                                 max_foliage_rule_checks, rules());
    scene_owner_capture capture(root_, lists, assets_, digest_, std::nullopt, part->made, scan, plants, nobody,
                                layouts_);
    capture.capture_paint(part->paint);
    const auto& things = filled(square.things);
    std::size_t owners = 0;
    for (const auto list : owned_lists)
        owners += list == thing_list::roof ? 0 : things.of(list).size();
    try {
        payer.pay_owners(owners);
        add_objects(square, capture);
        // One building is made after the other, and a change can bring in a larger model than the layout knows.
        std::uint64_t largest = 0;
        for (const auto& instance : lists.instances)
            if (!instance.removed) {
                know_layout(instance, *part);
                largest = std::max(largest, buildings().building_room(instance));
            }
        const budget_room building(budget_, largest);
        part->loose = capture.add_part();
        part->paint.finish_part(scan);
        add_grounds(square.place, *part, plants);
        plants.finish();
    } catch (...) {
        // The capture has its own word for a limit, and this one is that of the window.
        if (payer.is_empty())
            throw budget_exceeded{};
        throw;
    }
    if (payer.is_empty())
        throw budget_exceeded{};
    part->bytes += payer.paid();
    return part;
}

} // namespace khaoz::worlddata::map
