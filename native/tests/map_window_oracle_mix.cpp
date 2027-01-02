#include "map_window_oracle_mix.hpp"

#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/surface_patch.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <charconv>
#include <cstdint>
#include <map>
#include <optional>
#include <random>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

using namespace khaoz::worlddata::map;

struct text_range {
    std::size_t first;
    std::size_t end;
};

text_range range_of(std::string_view source, const json_value& value) {
    auto reader = value.tokens();
    const auto before = reader.position();
    const auto start = source.find_first_not_of(" \t\r\n:,", before);
    REQUIRE(start != std::string_view::npos);
    const auto parent_depth = reader.depth();
    const auto kind = reader.read();
    using enum khaoz::worlddata::json::token;
    if (kind == start_array || kind == start_object) {
        while (reader.depth() != parent_depth) {
            const auto next = reader.read();
            REQUIRE(next != none);
        }
    }
    return {start, reader.position()};
}

std::optional<text_range> member_range(std::string_view source, std::string_view key) {
    const auto field = member_named(json_value::document(source), key);
    return field ? std::optional(range_of(source, *field)) : std::nullopt;
}

void set_member(std::string& document, std::string_view key, std::string_view value) {
    if (const auto field = member_range(document, key)) {
        document.replace(field->first, field->end - field->first, value);
        return;
    }
    const auto last = document.rfind('}');
    REQUIRE(last != std::string::npos);
    std::string entry(",");
    entry += '"';
    entry += key;
    entry += "\":";
    entry += value;
    document.insert(last, entry);
}

void append_members(std::string& parent, std::string_view child, std::string_view key) {
    const auto source = member_range(child, key);
    if (!source)
        return;
    const auto inside = child.substr(source->first + 1, source->end - source->first - 2);
    if (inside.find_first_not_of(" \r\n\t") == std::string_view::npos)
        return;
    const auto target = member_range(parent, key);
    if (!target) {
        set_member(parent, key, child.substr(source->first, source->end - source->first));
        return;
    }
    REQUIRE(parent[target->first] == '[');
    const auto existing = std::string_view(parent).substr(target->first + 1, target->end - target->first - 2);
    std::string addition;
    if (existing.find_first_not_of(" \r\n\t") != std::string_view::npos)
        addition += ',';
    addition += inside;
    parent.insert(target->end - 1, addition);
}

using substitutions = std::map<std::string, std::string, std::less<>>;

std::string rewrite(std::string_view source, const substitutions& names) {
    khaoz::worlddata::json::token_reader reader(source);
    std::string result;
    std::size_t cursor = 0;
    using enum khaoz::worlddata::json::token;
    bool identifier = false;
    for (auto kind = reader.read(); kind != none && kind != end; kind = reader.read()) {
        if (kind == name) {
            const auto field = reader.text();
            identifier = field == "id" || field == "ownerId" || field == "instanceId" || field == "storeyId" ||
                         field == "surfaceId" || field == "paintTargetSurfaceId" || field == "semanticSha256" ||
                         field == "worldId" || field == "assetId" || field == "resourceId" ||
                         field == "renderMaterial" || field == "name";
            continue;
        }
        if (kind != string || reader.escaped() || !identifier)
            continue;
        const auto at = names.find(reader.text());
        if (at == names.end())
            continue;
        const auto prefix_end = reader.position() - reader.text().size() - 1;
        result += source.substr(cursor, prefix_end - cursor);
        result += at->second;
        cursor = reader.position() - 1;
    }
    result += source.substr(cursor);
    return result;
}

std::string remap_numeric_ids(std::string_view source, std::uint32_t offset) {
    using enum khaoz::worlddata::json::token;
    khaoz::worlddata::json::token_reader reader(source);
    std::string result;
    std::size_t cursor = 0;
    bool numeric = false;
    for (auto kind = reader.read(); kind != none && kind != end; kind = reader.read()) {
        if (std::exchange(numeric, kind == name && reader.text() == "numericId") && kind == string) {
            std::uint32_t id{};
            const auto text = reader.text();
            const auto [after, error] = std::from_chars(text.data(), text.data() + text.size(), id);
            REQUIRE(error == std::errc{});
            REQUIRE(after == text.data() + text.size());
            const auto until = reader.position() - text.size() - 1;
            result += source.substr(cursor, until - cursor);
            result += std::to_string(offset + id);
            cursor = reader.position() - 1;
        }
    }
    result += source.substr(cursor);
    return result;
}

std::string prefixed_map(std::string document, std::string_view namespace_prefix) {
    const auto map = map_trace::opened(open_map::from_memory(document));
    const auto lease = map->lease();
    const auto& picture = lease.picture();
    substitutions names;
    const auto add = [&](std::string_view name) {
        names.try_emplace(std::string(name), std::string(namespace_prefix) + '-' + std::string(name));
    };
    for (const auto& list : picture.surfaces)
        add(list.ground.id);
    if (const auto placements = member_named(json_value::document(document), "placements")) {
        placements->for_each_element([&](std::size_t, const json_value& row) {
            const auto id = map_prefab_inventory_trace::member_text(row, "id");
            const auto model = map_prefab_inventory_trace::member_text(row, "assetId");
            if (id != model)
                add(id);
        });
    }
    if (const auto prefabs = member_named(json_value::document(document), "prefabs"))
        if (const auto instances = member_named(*prefabs, "instances"))
            instances->for_each_element([&](std::size_t, const json_value& instance) {
                add(map_prefab_inventory_trace::member_text(instance, "id"));
                if (const auto bindings = member_named(instance, "bindings"))
                    if (const auto entries = member_named(*bindings, "entries"))
                        entries->for_each_element([&](std::size_t, const json_value& row) {
                            add(map_prefab_inventory_trace::member_text(row, "worldId"));
                        });
            });
    if (const auto water = member_named(json_value::document(document), "water"))
        if (const auto bodies = member_named(*water, "bodies"))
            bodies->for_each_element(
                [&](std::size_t, const json_value& row) { add(map_prefab_inventory_trace::member_text(row, "id")); });
    if (const auto intent = member_named(json_value::document(document), "buildingIntent"))
        for (std::string_view member : {"storeys", "lights", "markers", "roofLinks", "roofGroups"})
            if (const auto rows = member_named(*intent, member))
                rows->for_each_element([&](std::size_t, const json_value& row) {
                    add(map_prefab_inventory_trace::member_text(row, "id"));
                });
    if (const auto intent = member_named(json_value::document(document), "buildingIntent"))
        if (const auto markers = member_named(*intent, "markers"))
            markers->for_each_element(
                [&](std::size_t, const json_value& row) { add(map_prefab_inventory_trace::member_text(row, "name")); });
    const auto patches = member_named(json_value::document(document), "surfacePatches");
    REQUIRE(patches);
    const auto visit_patches = [&](auto work) {
        patches.value_or(json_value::document("[]")).for_each_element([&](std::size_t, const json_value& row) {
            const auto key = member_named(row, "key");
            REQUIRE(key);
            const auto decoded = map_prefab_inventory_trace::member_text(key.value_or(row), "surfaceId");
            const auto x = map_prefab_inventory_trace::member_text(key.value_or(row), "slotX");
            const auto z = map_prefab_inventory_trace::member_text(key.value_or(row), "slotZ");
            const patch_key_view before{decoded, std::stoll(x), std::stoll(z)};
            const auto location = range_of(document, row);
            work(before, std::string_view(document).substr(location.first, location.end - location.first));
        });
    };
    visit_patches([&](patch_key_view key, std::string_view bytes) {
        const auto patch = decode_surface_patch(bytes, key);
        REQUIRE(std::holds_alternative<surface_patch>(patch));
        for (const auto& record : std::get<surface_patch>(patch).data().records)
            add(record.id);
    });
    std::map<std::string_view, std::vector<patch_digest>, ordinal_less> digests;
    visit_patches([&](patch_key_view key, std::string_view bytes) {
        const auto found = names.find(key.surface_id);
        REQUIRE(found != names.end());
        const patch_key_view after{found->second, key.slot_x, key.slot_z};
        const auto patch = decode_surface_patch(rewrite(bytes, names), after);
        if (const auto* error = std::get_if<patch_error>(&patch))
            FAIL(after.surface_id << '/' << after.slot_x << '/' << after.slot_z
                                  << " reason=" << static_cast<unsigned>(error->first.reason)
                                  << " field=" << error->first.field_path().view());
        REQUIRE(std::holds_alternative<surface_patch>(patch));
        const auto digest = surface_patch_digest(std::get<surface_patch>(patch));
        REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(digest));
        digests[after.surface_id].push_back({after, std::get<khaoz::worlddata::digest256>(digest)});
    });
    const khaoz::fp::FpScope scope;
    for (const auto& surface : picture.surfaces) {
        root_surface descriptor = *surface.row;
        descriptor.id = names.at(std::string(surface.ground.id));
        if (descriptor.paint_target_surface_id)
            descriptor.paint_target_surface_id = names.at(*descriptor.paint_target_surface_id);
        const auto value =
            surface_digest(descriptor, patch_list_text(std::move(digests.at(*descriptor.id)), scope), scope);
        REQUIRE(value);
        REQUIRE(descriptor.semantic_sha256);
        names.emplace(descriptor.semantic_sha256.value_or(""), value.value_or(""));
    }
    return rewrite(document, names);
}

void merge_block(std::string& document, std::string_view ingredient, std::string_view key,
                 std::span<const std::string_view> arrays) {
    if (const auto input = member_range(ingredient, key)) {
        const auto added = ingredient.substr(input->first, input->end - input->first);
        const auto prior = member_range(document, key);
        if (prior) {
            auto merged = document.substr(prior->first, prior->end - prior->first);
            for (const auto member : arrays)
                append_members(merged, added, member);
            set_member(document, key, merged);
        } else {
            set_member(document, key, added);
        }
    }
}

void merge_assets(std::string& document, std::string_view ingredient) {
    struct root_asset {
        std::string digest;
        std::string definition;
    };
    std::map<std::string, root_asset, std::less<>> roots;
    const auto add = [&](std::string_view source) {
        if (const auto rows = member_named(json_value::document(source), "nativeAssets"))
            rows->for_each_element([&](std::size_t, const json_value& row) {
                const auto id = map_prefab_inventory_trace::member_text(row, "id");
                const auto digest = map_prefab_inventory_trace::member_text(row, "sha256");
                const auto text = range_of(source, row);
                auto definition = std::string(source.substr(text.first, text.end - text.first));
                const auto [prior, inserted] = roots.try_emplace(id, root_asset{digest, definition});
                if (inserted || prior->second.digest == digest)
                    return;
                REQUIRE(id == "root-scene");
                constexpr std::string_view rooms_root =
                    "c30e27d660fda7c10d38272cb11b97ab801a5eec43e57a3e429a3bd2d057e283";
                constexpr std::string_view terrain_root =
                    "64e51dbe1272fbff067d5c6c9d33bc7667bb0548154a0b1f766dd9dbacdc270c";
                REQUIRE(((prior->second.digest == rooms_root && digest == terrain_root) ||
                         (prior->second.digest == terrain_root && digest == rooms_root)));
                if (digest == rooms_root)
                    prior->second = {digest, std::move(definition)};
            });
    };
    add(document);
    add(ingredient);
    std::string combined("[");
    for (const auto& [id, row] : roots) {
        if (combined.size() > 1)
            combined += ',';
        combined += row.definition;
    }
    combined += ']';
    set_member(document, "nativeAssets", combined);
}

void merge_ingredient(std::string& document, std::string_view ingredient) {
    for (const std::string_view member : {"surfaces", "surfacePatches", "placements", "nativeResourceTransforms"})
        append_members(document, ingredient, member);
    merge_assets(document, ingredient);
    constexpr std::array<std::string_view, 6> intent{"storeys", "lights",     "markers",
                                                     "roofs",   "roofGroups", "roofLinks"};
    constexpr std::array<std::string_view, 2> prefabs{"instances", "transfers"};
    constexpr std::array<std::string_view, 1> layer_list{"layers"};
    constexpr std::array<std::string_view, 1> water_list{"bodies"};
    merge_block(document, ingredient, "buildingIntent", intent);
    merge_block(document, ingredient, "prefabs", prefabs);
    merge_block(document, ingredient, "foliage", layer_list);
    merge_block(document, ingredient, "water", water_list);
}

void separate_water(generated_map& map) {
    constexpr float distance = 32;
    std::ostringstream transforms;
    const auto digest = std::string(64, 'a');
    transforms << R"([{"kind":"Surface","ownerId":"floor","transform":{"x":)" << distance
               << R"(,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")" << digest
               << R"("},{"kind":"WaterBody","ownerId":"river","transform":{"x":)" << distance
               << R"(,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")" << digest << R"("}])";
    set_member(map.document, "nativeResourceTransforms", transforms.str());
    for (auto& border : map.borders)
        border.x += distance;
}

} // namespace

void append_window_fixture(std::string& document, std::string fixture, std::string_view prefix) {
    merge_ingredient(document, prefixed_map(std::move(fixture), prefix));
    set_member(document, "numericIdHighWaterMark", "\"1048576\"");
}

mixed_map make_mixed_map(std::uint32_t seed, std::optional<std::pair<map_kind, map_kind>> pair) {
    constexpr auto count = static_cast<std::uint32_t>(map_kind::count);
    std::mt19937 random(seed);
    std::array<bool, count> use{};
    if (pair) {
        use[static_cast<std::size_t>(pair->first)] = true;
        use[static_cast<std::size_t>(pair->second)] = true;
    } else {
        const auto number = 2 + random() % 4;
        for (std::uint32_t selected = 0; selected < number;) {
            const auto candidate = random() % count;
            if (!std::exchange(use[candidate], true))
                ++selected;
        }
    }
    mixed_map mix;
    std::vector<std::string> fragments;
    const bool with_paint = use[static_cast<std::size_t>(map_kind::paint)];
    const bool with_buildings = use[static_cast<std::size_t>(map_kind::buildings)];
    const bool with_plants = use[static_cast<std::size_t>(map_kind::plants)];
    for (std::uint32_t index = 0; index < count; ++index) {
        if (!use[index])
            continue;
        const auto kind = static_cast<map_kind>(index);
        const auto variant = static_cast<std::uint32_t>(random() % 256) * count + index;
        auto ingredient = kind == map_kind::crossed_floors ? make_crossed_floors(variant / count, !with_paint)
                                                           : make_map(variant, map_use::with_others);
        if (with_paint && kind == map_kind::buildings)
            continue;
        if (with_plants && kind == map_kind::water) {
            separate_water(ingredient);
            mix.separated_water = true;
        }
        mix.ingredients.push_back({kind, ingredient.borders});
        if (kind == map_kind::paint) {
            if (with_buildings) {
                const auto east = ingredient.document.find("\"id\": \"east\"");
                REQUIRE(east != std::string::npos);
                const auto scale = ingredient.document.find("\"scale\": 1", east);
                REQUIRE(scale != std::string::npos);
                ingredient.document.replace(scale, std::string_view("\"scale\": 1").size(), "\"scale\": 1.125");
                mix.ingredients.push_back({map_kind::buildings, {{1, -2, 1}, ingredient.borders.front()}});
            }
            mix.document = std::move(ingredient.document);
            if (with_plants) {
                const auto planted =
                    map_prefab_inventory_trace::file("fixtures/map/window-oracle/paint-plant-gap.json");
                constexpr std::array<std::string_view, 1> layers{"layers"};
                merge_block(mix.document, planted, "foliage", layers);
            }
        } else {
            auto authored = prefixed_map(std::move(ingredient.document), kind_name(kind));
            if (with_paint && !ingredient.assets.empty()) {
                set_member(authored, "nativeAssets", "[]");
                const substitutions shared{{"tree", "item"}, {"water-material", "pool-material"}};
                authored = rewrite(authored, shared);
            }
            fragments.push_back(remap_numeric_ids(authored, 4096U * (index + 1)));
        }
    }
    if (mix.document.empty()) {
        REQUIRE_FALSE(fragments.empty());
        mix.document = std::move(fragments.front());
        fragments.erase(fragments.begin());
    }
    for (const auto& ingredient : fragments)
        merge_ingredient(mix.document, ingredient);
    set_member(mix.document, "id", "\"window-mix\"");
    if (!member_range(mix.document, "playableBounds"))
        set_member(mix.document, "bounds", R"({"minX":-16384,"minZ":-16384,"maxX":16384,"maxZ":16384})");
    set_member(mix.document, "numericIdHighWaterMark", "\"1048576\"");
    return mix;
}

} // namespace map_window_oracle
