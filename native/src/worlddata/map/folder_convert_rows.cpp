#include "folder_convert_rows.hpp"

#include "folder_links.hpp"
#include "folder_numbers.hpp"
#include "map_json.hpp"
#include "map_tile_content.hpp"
#include "map_tile_write.hpp"
#include "root_table.hpp"
#include "scene_generation.hpp"
#include "typed_value.hpp"
#include "water_block.hpp"

#include "../json/js_escape.hpp"

#include "../files/folder_os.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <ranges>
#include <set>
#include <utility>

namespace khaoz::worlddata::map::conversion {
namespace {

constexpr std::string_view empty = "\"\"";

row_order order_of(thing_list list, const canonical_object& row) {
    const auto number_of_member = [&](std::string_view key) { return canonical_int64(row.at(key)).value(); };
    switch (list) {
    case thing_list::area:
        return {number_of_member("order")};
    case thing_list::transfer: {
        const canonical_object child(field(row.at("binding"), "child"));
        return {0, {row.at("instanceId"), child.at("kind"), child.at("key")}};
    }
    case thing_list::attachment:
        return {0, {row.at("placementId"), row.at("kind"), row.at("resourceId")}};
    case thing_list::transform:
        return {0, {row.at("kind"), row.at("ownerId"), empty}};
    case thing_list::roof:
        return {0, {row.at("scope"), row.at("kind"), row.at("id")}};
    case thing_list::plant_owner: {
        const canonical_object owner(row.at("owner"));
        return {number_of_member("layer"), {owner.at("scope"), owner.at("kind"), owner.at("id")}};
    }
    case thing_list::plant_mask:
        return {number_of_member("layer"), {row.at("id"), empty, empty}};
    default:
        return {0, {row.at("id"), empty, empty}};
    }
}

int compare(const row_order& left, const row_order& right) {
    if (left.number != right.number)
        return left.number < right.number ? -1 : 1;
    for (std::size_t at = 0; at < left.names.size(); ++at)
        if (const auto order = canonical_order(left.names[at], right.names[at]); order != 0)
            return order;
    return 0;
}

bool safe_asset_path(std::string_view quoted_path) {
    const auto units = canonical_units(quoted_path);
    std::u16string_view path(units);
    while (true) {
        const auto end = path.find(u'/');
        if (!files::valid_name(path.substr(0, end)))
            return false;
        if (end == std::u16string_view::npos)
            return true;
        path.remove_prefix(end + 1);
    }
}

/// A name as people read it, out of a row or as it is.
std::string plain(std::string_view text) {
    const bool quoted = text.size() > 1 && text.starts_with('"') && text.ends_with('"');
    return quoted ? canonical_decoded(text) : std::string(text);
}

} // namespace

convert_failure failure(convert_fault fault, std::string_view kind, std::string_view name,
                        std::optional<square_place> square) noexcept {
    return {fault, kind, name, square};
}

void refuse(convert_fault fault, std::string_view kind, std::string_view name, std::optional<square_place> square) {
    throw conversion_refused(failure(fault, plain(kind), plain(name), square));
}

void refuse_target(convert_fault fault, named row, named target, std::optional<square_place> square) {
    auto detail = failure(fault, plain(row.kind), plain(row.name), square);
    const auto kind = scene_kind(inside(target.kind));
    detail.target = check_target{kind ? name_of(*kind) : inside(target.kind), std::string_view(plain(target.name))};
    throw conversion_refused(std::move(detail));
}

std::string patch_name(patch_key_view key) {
    std::string name(key.surface_id);
    return name.append(" (")
        .append(std::to_string(key.slot_x))
        .append(",")
        .append(std::to_string(key.slot_z))
        .append(")");
}

void unreadable(const refusal& cause, std::string_view kind, std::string_view name) {
    if (cause.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    auto answer = failure(convert_fault::unreadable_source, kind, name);
    answer.reason = cause.reason;
    answer.cause = std::make_shared<const refusal>(cause);
    throw conversion_refused(std::move(answer));
}

void charge(folder_budget& budget, std::uint64_t bytes) {
    if (!budget.charge(bytes))
        throw budget_exceeded{};
}

std::string_view field(std::string_view object, std::string_view name) { return canonical_object(object).at(name); }

std::string_view inside(std::string_view text) { return text.starts_with('"') ? canonical_inside(text) : text; }

std::pmr::vector<std::string_view> rows::items(std::string_view text) {
    std::pmr::vector<std::string_view> result(&memory);
    if (!text.empty()) {
        result.resize(canonical_cells(text, {}));
        static_cast<void>(canonical_cells(text, result));
    }
    return result;
}

square_place square_at(double x, double z, std::string_view kind, std::string_view name) {
    const auto axis = [](double metres) -> std::optional<std::int32_t> {
        const auto index = std::floor(metres / square_metres);
        if (!std::isfinite(index) || index < std::numeric_limits<std::int32_t>::min() ||
            index > std::numeric_limits<std::int32_t>::max())
            return std::nullopt;
        return static_cast<std::int32_t>(index);
    };
    const auto sx = axis(x), sz = axis(z);
    if (!sx || !sz)
        refuse(convert_fault::square_out_of_range, kind, name);
    const square_place square{*sx, *sz};
    if (!square_in_range(square))
        refuse(convert_fault::square_out_of_range, kind, name, square);
    return square;
}

rows::rows(const fp::FpScope& active, folder_budget& account, const map_root& source)
    : scope(active), budget(account), root(source), memory(account) {
    for (const auto& floor : root.surfaces()) {
        if (!floor.id || !floor.frame)
            refuse(convert_fault::unreadable_source, "surface", floor.id ? *floor.id : "");
        if (!frames_.emplace(*floor.id, &*floor.frame).second)
            refuse(convert_fault::duplicate_name, "surface", *floor.id);
    }
    if (const auto* transforms = root.resource_transforms())
        for (const auto& row : transforms->rows())
            if (!transforms_.emplace(name_key{row.kind, row.owner_id}, &row).second)
                refuse(convert_fault::duplicate_name, "transform", row.owner_id);
}

std::string_view rows::keep(std::string text) {
    charge(budget, text.capacity() + 1);
    texts_.push_back(std::move(text));
    return texts_.back();
}

std::string typed_member(const fp::FpScope& scope, const map_root& root, std::string_view name) {
    const auto members = members_of(type_named("MapDocument"));
    const auto info = std::ranges::find(members, name, &table_member::name);
    if (info == members.end())
        return {};
    const auto found = root.member(name);
    if (!found || found->kind() == json_kind::null)
        return std::string(info->fallback);
    value_reading reading{scope, {}};
    return text_of(scope, [&](form_writer& out) { write_value(info->value, *found, out, reading); });
}

std::string_view rows::root_member(std::string_view name) {
    const auto found = root.member(name);
    const budget_room work(budget, row_form::typed_bytes(found ? static_cast<std::size_t>(found->compact_size()) : 0));
    return keep(typed_member(scope, root, name));
}

std::string_view rows::block(std::string_view name, const root_block* value) {
    if (value == nullptr)
        return {};
    const auto member = root.member(name);
    const budget_room work(budget,
                           row_form::typed_bytes(member ? static_cast<std::size_t>(member->compact_size()) : 0));
    return keep(text_of(scope, [&](form_writer& out) { value->write(out); }));
}

std::string_view rows::omit(std::string_view row, std::span<const std::string_view> names) {
    const budget_room work(budget, 3 * row.size() + 64);
    const canonical_object members(row);
    return keep(text_of(scope, [&](form_writer& out) {
        std::vector<form_writer::member> fields;
        for (const auto& [name, value] : members.members())
            if (!names_contain(names, name))
                fields.push_back({name, [&out, value] { out.encoded(value); }});
        out.object(std::move(fields));
    }));
}

std::string_view rows::with_no_tags(std::string_view row) {
    const budget_room work(budget, row.size() + 16);
    return keep(std::string(row.substr(0, row.size() - 1)).append(R"(,"tags":[]})"));
}

std::string_view rows::replaced(std::string_view row, std::span<const canonical_member> values) {
    std::size_t added = 0;
    for (const auto& value : values)
        added += value.value.size();
    const budget_room work(budget, 3 * (row.size() + added) + 64);
    const canonical_object members(row);
    return keep(text_of(scope, [&](form_writer& out) {
        std::vector<form_writer::member> fields;
        for (const auto& [name, value] : members.members()) {
            const auto other = std::ranges::find(values, name, &canonical_member::name);
            const auto text = other == values.end() ? value : other->value;
            fields.push_back({name, [&out, text] { out.encoded(text); }});
        }
        out.object(std::move(fields));
    }));
}

std::string_view rows::prefix(std::string_view row, integer_member member) {
    const budget_room work(budget, 3 * row.size() + 128);
    auto text =
        text_of(scope, [&](form_writer& out) { out.object({{member.name, [&] { out.integer(member.value); }}}); });
    text.pop_back();
    return keep(text.append(",").append(row.substr(1)));
}

void rows::put(thing_list list, std::string_view row, square_place square) {
    const canonical_object object(row);
    things.push_back({square, list, row, order_of(list, object)});
}

void rows::add_home(std::string_view kind, std::string_view id, square_place square) {
    if (!homes_.emplace(name_key{kind, id}, square).second)
        refuse(convert_fault::duplicate_name, kind, id, square);
}

std::optional<square_place> rows::find_home(named owner) const {
    const auto stands = [](const auto& homes, name_key key) {
        const auto found = homes.find(key);
        return found == homes.end() ? std::nullopt : std::optional(found->second);
    };
    const name_key key{owner.kind, owner.name};
    if (const auto found = stands(homes_, key))
        return found;
    if (const auto found = stands(bound_homes_, key))
        return found;
    const auto kind = scene_kind(inside(owner.kind));
    if (links_ == nullptr || !kind)
        return std::nullopt;
    const auto object = links_->homes.find({*kind, canonical_decoded(owner.name)});
    if (object == links_->homes.end() || object->second.kind != check_kind::placement)
        return std::nullopt;
    std::string quoted("\"");
    json::append_escaped(quoted, object->second.id);
    return stands(homes_, {R"("Placement")", quoted.append("\"")});
}

square_place rows::home(named owner, named row) const {
    if (const auto found = find_home(owner))
        return *found;
    refuse_target(convert_fault::missing_target, row, owner);
}

void rows::add_squares(std::span<missing_name> names) const {
    std::multimap<link_name, missing_name*, link_name_less> rows_of;
    for (auto& row : names)
        rows_of.emplace(link_name{row.row, row.name}, &row);
    std::array<bool, check_kind_names.size()> asked{};
    for (const auto& row : names)
        asked.at(static_cast<std::size_t>(row.row)) = true;
    const auto stands = [&](check_kind kind, std::string_view name, square_place square) {
        for (auto [row, end] = rows_of.equal_range({kind, name}); row != end; ++row)
            row->second->square = square;
    };
    for (const auto& row : things) {
        const auto kind = kind_of_list(row.list);
        if (!kind || !asked.at(static_cast<std::size_t>(*kind)))
            continue;
        const bool of_layer = row.list == thing_list::plant_owner || row.list == thing_list::plant_mask;
        const std::string_view layer =
            of_layer ? root.foliage()->layers.at(static_cast<std::size_t>(row.order.number - 1)).id
                     : std::string_view{};
        stands(*kind, name_of_row(row.list, canonical_object(row.text), layer), row.square);
    }
    for (const auto& row : ground) {
        std::string surface;
        stands(check_kind::patch, scene_patch_id(key_from(conversion::field(row.text, "key"), surface)), row.square);
        for (const auto record : canonical_items(conversion::field(row.text, "records")))
            stands(check_kind::record, canonical_decoded(conversion::field(record, "id")), row.square);
    }
}

square_place rows::home_of(const canonical_object& reference, named row) const {
    return home({reference.at("kind"), reference.at("id")}, row);
}

const standalone_transform* rows::transform_of(std::string_view kind, std::string_view id) const {
    const auto found = transforms_.find({kind, id});
    return found == transforms_.end() ? nullptr : found->second;
}

std::optional<effective_transform> rows::pose(std::string_view kind, std::string_view id) const {
    const auto* transform = transform_of(kind, id);
    return transform == nullptr ? std::nullopt : std::optional(transform->pose);
}

void rows::route_tiles(const map_tile_lists& lists) {
    if (!lists.sculpt.empty())
        refuse(convert_fault::old_height_field, "sculpt", {});
    const auto add = [&](const auto& entities, thing_list list, std::string_view kind) {
        if (!entities)
            return;
        for (const auto& entity : *entities) {
            if (!entity)
                refuse(convert_fault::unreadable_source, kind, {});
            const auto id = lists.view(entity->id).value_or("");
            const auto square = square_at(entity->x, entity->z, kind, id);
            auto row = keep(text_of(scope, [&](form_writer& out) { write_map_tile_row(out, lists, *entity); }));
            if (!entity->tags) {
                // C# binds no object without tags.
                if (list == thing_list::placement)
                    refuse(convert_fault::unreadable_source, kind, id);
                row = with_no_tags(row);
            }
            add_home(kind, field(row, "id"), square);
            put(list, row, square);
        }
    };
    add(lists.placements, thing_list::placement, R"("Placement")");
    add(lists.spawns, thing_list::spawn, R"("Spawn")");
    add(lists.player_spawns, thing_list::player_spawn, R"("PlayerSpawn")");
}

void rows::order_things() {
    std::ranges::sort(things, [](const thing_row& left, const thing_row& right) {
        if (const auto order = place_order(left.square, right.square); order != 0)
            return order < 0;
        if (left.list != right.list)
            return left.list < right.list;
        return compare(left.order, right.order) < 0;
    });
    const auto duplicate = std::ranges::adjacent_find(things, [](const thing_row& a, const thing_row& b) {
        return a.square == b.square && a.list == b.list && compare(a.order, b.order) == 0;
    });
    if (duplicate != things.end()) {
        const auto name = thing_list_names[static_cast<std::size_t>(duplicate->list)];
        const auto id = canonical_object(duplicate->text).find("id").value_or(duplicate->order.names.front());
        refuse(convert_fault::duplicate_name, name, id, duplicate->square);
    }
}

void rows::check_settings() {
    mark_ = root_member("numericIdHighWaterMark");
    if (canonical_int64(inside(mark_)).value_or(0) >= first_square_number)
        refuse(convert_fault::old_mark_too_high, "settings", "numericIdHighWaterMark");
    assets_ = root_member("nativeAssets");
    std::pmr::set<std::string_view> ids(&memory);
    for (const auto asset : items(assets_)) {
        const canonical_object row(asset);
        const auto id = row.at("id");
        if (!safe_asset_path(row.at("path")))
            refuse(convert_fault::unsafe_asset_path, "asset", canonical_decoded(id));
        if (!ids.insert(id).second)
            refuse(convert_fault::duplicate_name, "asset", canonical_decoded(id));
    }
}

std::string rows::settings() {
    const auto display = root_member("displayName"), bounds = root_member("bounds"),
               playable = root_member("playableBounds");
    const auto recipe = root_member("supportRecipe"), resolver = root_member("resolverIdentity");

    std::pmr::vector<std::string_view> floors(&memory);
    for (const auto surface : items(root_member("surfaces"))) {
        const auto id = canonical_decoded(field(surface, "id"));
        if (!floors_.contains(id))
            floors.push_back(omit(surface, std::array<std::string_view, 1>{"semanticSha256"}));
    }

    std::uint64_t compact_bound = display.size() + bounds.size() + playable.size() + recipe.size() + resolver.size() +
                                  assets_.size() + mark_.size() + foliage_.size() + prefabs_.size() + intent_.size() +
                                  512;
    for (const auto floor : floors)
        compact_bound += floor.size() + 1;
    if (const auto* water = root.water())
        for (const auto& medium : water->media())
            compact_bound += 6 * medium.key.size() + 128;
    const budget_room compact_room(budget, 3 * compact_bound);
    const auto compact = text_of(scope, [&](form_writer& out) {
        std::vector<form_writer::member> members;
        const auto raw = [&](std::string_view key, std::string_view value) {
            if (!value.empty())
                members.push_back({key, [&out, value] { out.encoded(value); }});
        };
        raw("formatVersion", "10");
        raw("id", root_member("id"));
        if (display != empty)
            raw("displayName", display);
        raw("squareMetres", "64");
        raw("regionSquares", "8");
        if (root.tile_size() != folder_default_tile_size)
            members.push_back({"tileSize", [&] { out.number(root.tile_size()); }});
        raw("bounds", bounds);
        raw("playableBounds", playable);
        raw("supportRecipe", recipe);
        members.push_back({"surfaces", [&] {
                               out.array([&] {
                                   for (const auto floor : floors)
                                       out.encoded(floor);
                               });
                           }});
        if (const auto* water = root.water()) {
            members.push_back({"water", [&out, water, this] {
                                   std::pmr::vector<const water_medium*> media(&memory);
                                   for (const auto& medium : water->media())
                                       media.push_back(&medium);
                                   std::ranges::sort(media, [](const auto* a, const auto* b) {
                                       return ordinal_less{}(a->key, b->key);
                                   });
                                   out.object({{"media", [&] {
                                                    out.array([&] {
                                                        for (const auto* medium : media)
                                                            write_water_medium(out, *medium);
                                                    });
                                                }}});
                               }});
        }
        raw("nativeAssets", assets_);
        raw("numericIdHighWaterMark", mark_);
        raw("resolverIdentity", resolver);
        if (!prefabs_.empty())
            raw("prefabs", omit(prefabs_, std::array<std::string_view, 3>{"instances", "transfers", "attachments"}));
        if (!intent_.empty())
            raw("buildingIntent", omit(intent_, std::array<std::string_view, 6>{"roofLinks", "roofGroups", "lights",
                                                                                "markers", "roofs", "storeys"}));
        if (!foliage_.empty()) {
            members.push_back(
                {"foliage", [&] {
                     out.object({
                         {"payloadVersion", [&] { out.encoded(field(foliage_, "payloadVersion")); }},
                         {"layers",
                          [&] {
                              out.array([&] {
                                  std::int32_t number = 0;
                                  for (const auto layer : items(field(foliage_, "layers"))) {
                                      const canonical_object fields(layer);
                                      const auto owners = settings_owners(fields);
                                      std::vector<form_writer::member> values{{"number", [&] { out.integer(number); }}};
                                      if (++number > 65535)
                                          refuse(convert_fault::over_limit, "layer", fields.at("id"));
                                      constexpr std::array<std::string_view, 3> moved{"exceptionMasks", "ownerSupports",
                                                                                      "chunks"};
                                      for (const auto& [name, value] : fields.members()) {
                                          if (name == "width") {
                                              values.push_back({"firstX", [&] { out.integer(0); }});
                                              values.push_back({"firstZ", [&] { out.integer(0); }});
                                          }
                                          if (!names_contain(moved, name))
                                              values.push_back({name, [&out, value] { out.encoded(value); }});
                                          if (name == "clearanceRules" && !owners.empty())
                                              values.push_back({"ownerSupports", [&] {
                                                                    out.array([&] {
                                                                        for (const auto owner : owners)
                                                                            out.encoded(owner);
                                                                    });
                                                                }});
                                      }
                                      out.object(std::move(values));
                                  }
                              });
                          }},
                     });
                 }});
        }
        out.object(std::move(members));
    });
    return indented_form(compact, budget);
}

} // namespace khaoz::worlddata::map::conversion
