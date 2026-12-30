#include "map_prefab_inventory_trace.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/effective_context.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/foliage_json.hpp"
#include "worlddata/map/prefab_digest.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/prefab_reconcile.hpp"
#include "worlddata/map/prefab_reference_edit.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/surface_session.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <map>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

template <typename Rows, typename Render> std::string join(const Rows& rows, char separator, Render render) {
    std::string output;
    bool more = false;
    for (const auto& row : rows) {
        if (std::exchange(more, true))
            output.push_back(separator);
        output.append(render(row));
    }
    return output;
}

std::string pair(std::string_view kind, std::string_view id) { return std::string(kind).append(":").append(id); }

std::string key(prefab_child_key value) { return pair(value.kind, value.key); }

std::string bits(effective_transform value) {
    return join(std::array{value.x, value.y, value.z, value.yaw_radians, value.scale}, ',',
                [](auto n) { return std::to_string(std::bit_cast<std::int64_t>(n)); });
}

std::string patch(std::optional<patch_key_view> value) {
    if (!value)
        return "-";
    return std::string(value->surface_id)
        .append("~")
        .append(std::to_string(value->slot_x))
        .append("~")
        .append(std::to_string(value->slot_z));
}

std::string geometry(const effective_context& context) {
    const auto view = context.source();
    const auto surfaces = join(view.surfaces, ',', [](const auto& row) {
        return std::string(row.ground.id).append("~").append(row.semantic_digest);
    });
    const auto patches = join(
        view.patches, ',', [](const auto& row) { return patch(row.patch->data().key).append("~").append(row.digest); });
    const auto children = join(context.enumeration().children, ',', [](const auto& row) {
        REQUIRE(row.payload != nullptr);
        prefab_remap_storage memory;
        auto listed = prefab_document::borrow_prefab_child(*row.payload);
        listed.references = remapped_prefab_slots(listed, memory, true);
        const auto hash = prefab_child_digest(listed);
        if (const auto* failure = std::get_if<refusal>(&hash))
            FAIL(map_root_trace::refusal_row(*failure));
        return std::get<std::string>(hash);
    });
    const auto storeys = join(view.storeys, ',', [](const auto& row) {
        return std::string(row.id)
            .append("~")
            .append(row.instance.value_or("-"))
            .append("~")
            .append(std::to_string(row.version));
    });
    return std::string(view.digest)
        .append(";")
        .append(surfaces)
        .append(";")
        .append(patches)
        .append(";")
        .append(children)
        .append(";")
        .append(storeys);
}

std::array<std::string, 9> rows(const effective_enumeration& output) {
    return {
        join(output.children, ',',
             [](const auto& row) {
                 auto result = key(row.key);
                 if (row.key.kind == "Placement")
                     result.append("~").append(row.numeric_id ? std::to_string(*row.numeric_id) : "-");
                 return result;
             }),
        join(output.transforms, ',',
             [](const auto& row) { return pair(row.kind, row.owner_id).append("~").append(bits(row.pose)); }),
        join(output.owners, ',', [](const auto& row) { return key(row.key).append("~").append(row.placement); }),
        join(materialize_effective_roofs(*output.roofs), ',',
             [](const auto& roof) {
                 return std::string(roof.scope).append("~").append(roof.kind).append("~").append(roof.id);
             }),
        join(output.storey_owners, ',',
             [](const auto& row) { return std::string(row.storey).append("~").append(row.instance); }),
        join(output.standalone_ids, ',', [](auto id) { return id; }),
        join(output.attachments, ',',
             [](const auto& row) {
                 return std::string(row.placement_id)
                     .append("~")
                     .append(row.resource_id)
                     .append("~")
                     .append(row.kind)
                     .append("~")
                     .append(join(row.children, '/', [](const auto& child) {
                         return key(child.local_child)
                             .append("~")
                             .append(child.world_id)
                             .append("~")
                             .append(patch(child.anchor))
                             .append("~")
                             .append(bits(child.owner_local_pose))
                             .append("~")
                             .append(child.source_digest);
                     }));
             }),
        hex_text(output.digest_prefix.digest()),
        join(output.light_frames, ',',
             [](const auto& row) {
                 const auto& pose = row.local;
                 return std::string(row.light).append("~").append(
                     bits({pose.position.x == 0 ? 0.0 : pose.position.x, pose.position.y == 0 ? 0.0 : pose.position.y,
                           pose.position.z == 0 ? 0.0 : pose.position.z, pose.yaw_radians == 0 ? 0.0 : pose.yaw_radians,
                           pose.scale}));
             }),
    };
}

std::string parts_digest(std::string_view parts) {
    auto hash = digest_stream({"kemap/effective-resources/1\0", 28});
    std::string canonical = R"({"parts":[")";
    for (const auto character : parts)
        if (character == ',')
            canonical.append(R"(",")");
        else
            canonical.push_back(character);
    canonical.append(R"("])");
    hash.append(std::as_bytes(std::span(canonical)));
    return hex_text(hash.digest());
}

void check(const effective_enumeration_result& result, std::string_view expected, bool metadata,
           std::optional<std::string_view> expected_water = {}) {
    if (const auto* error = std::get_if<refusal>(&result)) {
        CHECK(map_root_trace::refusal_row(*error) == expected);
        return;
    }
    const auto output = std::get<std::shared_ptr<const effective_enumeration>>(result);
    effective_context_result context = refusal(refusal_reason::prefab_state_unreadable);
    if (!metadata) {
        context = build_effective_context(output);
        if (const auto* failure = std::get_if<refusal>(&context)) {
            CHECK(map_root_trace::refusal_row(*failure) == expected);
            return;
        }
    }
    REQUIRE_FALSE(expected.starts_with("E|"));
    const auto wanted = columns<10>(expected, '|');
    const auto actual = rows(*output);
    for (std::size_t i = 0; i < actual.size(); ++i) {
        CAPTURE(i);
        if (i == 7)
            CHECK(actual[i] == parts_digest(wanted[i]));
        else
            CHECK(actual[i] == wanted[i]);
    }
    std::map<std::pair<std::string_view, std::string_view>, effective_transform> placements;
    for (const auto& pose : output->transforms)
        placements.try_emplace(std::pair(pose.kind, pose.owner_id), pose.pose);
    for (const auto& child : output->children)
        CHECK(bits(child.pose) == bits(placements.at(std::pair(child.key.kind, child.key.key))));
    if (metadata) {
        CHECK(std::ranges::all_of(output->children, [](const auto& row) { return row.payload == nullptr; }));
    } else {
        const auto& effective = *std::get<std::shared_ptr<const effective_context>>(context);
        if (expected_water) {
            const auto& bodies = effective.enumeration().authored.water_bodies;
            REQUIRE(bodies.has_value());
            CHECK_FALSE(filled(bodies).empty());
            CHECK(join(effective.water_sources(), ',', [](const auto* body) { return body->id; }) == *expected_water);
        }
        const auto rendered = geometry(effective);
        const auto actual_geometry = columns<5>(rendered, ';');
        const auto expected_geometry = columns<5>(wanted.back(), ';');
        for (std::size_t i = 0; i < actual_geometry.size(); ++i) {
            CAPTURE(i);
            CHECK(actual_geometry[i] == expected_geometry[i]);
        }
    }
}

struct tiled_selection {
    std::shared_ptr<const map_tile_content> tile;
    std::vector<prefab_placement> placements;
    std::array<patch_answer, 2> payloads{};
    std::array<effective_authored_patch, 2> patches{};
    std::array<prefab_attachment_transfer, 1> attachments{};
    std::array<standalone_transform, 1> transforms{};
    std::array<prefab_storey, 1> storeys{{{1, "selected-floor", "Selected floor", {}}}};
    std::string pin;
};

effective_authored_rows selected_tiled(const map_root& root, std::string_view pin) {
    const auto opened = open_map::from_folder("fixtures/map/maps/shore/tiled");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto storage = generation_files::open(map.lease());
    REQUIRE(std::holds_alternative<generation_files>(storage));
    auto tile = std::get<generation_files>(storage).tile({0, 0});
    REQUIRE(std::holds_alternative<tile_cell::content>(tile));
    auto owned = std::make_shared<tiled_selection>();
    owned->pin = pin;
    owned->tile = std::get<tile_cell::content>(std::move(tile));
    REQUIRE(owned->tile != nullptr);
    const auto& placements = owned->tile->lists.placements;
    REQUIRE(placements.has_value());
    for (const auto& row : filled(placements)) {
        REQUIRE(row.has_value());
        owned->placements.push_back(effective_placement(owned->tile->lists, filled(row)));
    }
    std::ranges::sort(owned->placements, ordinal_less{}, &prefab_placement::id);
    REQUIRE(owned->placements.size() == 2);

    space_scope scope;
    scope.minimum = {-16, -16};
    scope.maximum = {16, 16};
    auto session = surface_session::open(map.lease(), scope);
    REQUIRE(std::holds_alternative<std::unique_ptr<surface_session>>(session));
    constexpr std::array<patch_key_view, 2> keys{{{"floor", 0, 0}, {"floor", -1, 0}}};
    for (std::size_t index = 0; index < keys.size(); ++index) {
        auto found = std::get<std::unique_ptr<surface_session>>(session)->read(keys[index]);
        REQUIRE(std::holds_alternative<patch_answer>(found));
        auto& row = owned->payloads[index] = std::get<patch_answer>(std::move(found));
        REQUIRE(row.patch != nullptr);
        owned->patches[index].patch = row.patch.get();
        if (index == 0)
            owned->patches[index].digest = foliage::parse_digest(row.semantic_sha256);
    }

    constexpr std::string_view captured = "outside";
    owned->attachments[0] = {owned->placements.front().id,
                             "captured",
                             std::string_view("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
                             "Support",
                             {{{"Record", captured}, captured, keys.front(), {0, 0, 0, 0, 1}, owned->pin}},
                             false};
    owned->transforms[0] = {"Record", captured, {1, 2, 3, 0.25, 2}, owned->pin};
    const auto surface = std::ranges::find(root.surfaces(), std::optional(std::string("floor")), &root_surface::id);
    REQUIRE(surface != root.surfaces().end());
    return {.placements = std::span<const prefab_placement>(owned->placements),
            .instances = std::span<const prefab_instance>{},
            .attachments = std::span<const prefab_attachment_transfer>(owned->attachments),
            .transforms = std::span<const standalone_transform>(owned->transforms),
            .roofs = std::span<const prefab_reference>{},
            .backing = owned,
            .geometry = {std::span(&*surface, 1), std::span<const effective_authored_patch>(owned->patches)},
            .transfers = std::span<const prefab_binding_transfer>{},
            .roof_links = std::span<const prefab_roof_link>{},
            .roof_groups = std::span<const prefab_roof_group>{},
            .lights = std::span<const prefab_light>{},
            .markers = std::span<const prefab_marker>{},
            .storeys = std::span<const prefab_storey>(owned->storeys),
            .water_media = std::span<const water_medium>{},
            .water_bodies = std::span<const water_body>{}};
}

void compare(bool seeded) {
    std::ifstream input("fixtures/map/effective-children.tsv");
    REQUIRE(input.good());
    std::size_t tested = 0;
    std::string line;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<6>(line, '\t');
        if ((row[0].starts_with("seed-") || row[0].starts_with("repeated-")) != seeded)
            continue;
        CAPTURE(row[0]);
        constexpr std::string_view selected = "selected-tiled:";
        const bool scoped = row[2].starts_with(selected);
        const auto form = row[2] == "tiled" || scoped ? root_form::manifest : root_form::document;
        const auto parsed = read_map_root(row[3], {form, {}, {}});
        if (const auto* error = std::get_if<refusal>(&parsed))
            FAIL(map_root_trace::refusal_row(*error));
        const auto root = std::get<std::shared_ptr<const map_root>>(parsed);
        const auto graph = source(*root, row[1], "fixtures/map/prefab-instance-files.json");
        const auto verified = verify_assets(graph);
        if (const auto* error = std::get_if<refusal>(&verified))
            FAIL(map_root_trace::refusal_row(*error));
        if (const auto* failure = std::get_if<findings_refusal>(&verified))
            FAIL(map_root_trace::refusal_row(failure->first));
        const auto assets = std::get<std::shared_ptr<const verified_assets>>(verified);
        effective_enumeration_options options{.root_digest = "trace-root"};
        if (row[2] == "selected-empty")
            options.authored.geometry.patches = std::span<const effective_authored_patch>{};
        if (scoped)
            options.authored = selected_tiled(*root, row[2].substr(selected.size()));
        if (row[0] == "public-rooms") {
            const auto cache = prepare_prefab_document(*root, assets);
            REQUIRE(std::holds_alternative<std::shared_ptr<const prefab_document::prefab_base_cache>>(cache));
            options.checked_bases = std::get<std::shared_ptr<const prefab_document::prefab_base_cache>>(cache);
        }
        const auto full = enumerate_effective_children(root, assets, options);
        options.metadata_only = true;
        const auto metadata = enumerate_effective_children(root, assets, options);
        options.authored = {};
        const auto expected_water =
            row[0] == "authored-and-prefab-water" ? std::optional<std::string_view>("east/pool") : std::nullopt;
        check(full, row[4], false, expected_water);
        check(metadata, row[5], true);
        if (scoped) {
            const auto& enumeration = std::get<std::shared_ptr<const effective_enumeration>>(full);
            const auto context = build_effective_context(enumeration);
            REQUIRE(std::holds_alternative<std::shared_ptr<const effective_context>>(context));
            CHECK(std::get<std::shared_ptr<const effective_context>>(context)->water_sources().empty());
            const auto& links = enumeration->authored.roof_links;
            REQUIRE(links.has_value());
            CHECK(filled(links).empty());
        }
        ++tested;
    }
    CHECK(tested > 0);
}
} // namespace

TEST_CASE("whole and tiled effective geometry keeps managed order and pose bits" *
          doctest::test_suite("map_effective_children")) {
    compare(false);
}

TEST_CASE("generated effective instances keep managed results and first refusals" *
          doctest::test_suite("map_effective_children_seeds")) {
    compare(true);
}
