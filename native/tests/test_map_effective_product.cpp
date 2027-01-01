#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/effective_annotation_digest.hpp"
#include "worlddata/map/effective_product.hpp"
#include "worlddata/map/leased_ground.hpp"
#include "worlddata/map/prefab_reconcile.hpp"
#include "worlddata/map/prefab_reference_edit.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_acquisition_admission.hpp"
#include "worlddata/map/scene_merge.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"
#include "worlddata/map/scoped_scene.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <fstream>
#include <iomanip>
#include <memory>
#include <ostream>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace map_prefab_inventory_trace;

template <typename Rows, typename Render> std::string join(const Rows& rows, char separator, Render render) {
    std::string result;
    bool first = true;
    for (const auto& row : rows) {
        if (!std::exchange(first, false))
            result.push_back(separator);
        result.append(render(row));
    }
    return result;
}

std::string bits(float value) {
    std::ostringstream text;
    text << std::hex << std::setfill('0') << std::setw(8) << std::bit_cast<std::uint32_t>(value);
    return text.str();
}

std::string exact(exact_value value) {
    auto text = std::to_string(value.numerator());
    if (value.denominator() != 1)
        text.append("/").append(std::to_string(value.denominator()));
    return text;
}

std::string point(exact_point value) { return exact(value.x) + "," + exact(value.y) + "," + exact(value.z); }

std::string refused(const refusal& error) {
    std::string text = "E|" + std::to_string(static_cast<unsigned>(error.reason));
    text.append("|").append(error.entity_id().view());
    text.append("|").append(error.subject_kind().view());
    text.append("|").append(error.marker_id().view());
    text.append("|").append(error.placement_id().view());
    text.push_back('|');
    if (error.has(refusal_field::support_status))
        text += std::to_string(error.support_status());
    return text;
}

std::string support_answer(std::string_view id, const support_result& support) {
    return std::string(id) + "," + std::string(support.face ? support.face->owner : std::string_view{}) + "," +
           bits(support.world_y);
}

std::array<std::string, 13> answer(const effective_product& value) {
    const auto water = value.annotations().water ? &*value.annotations().water : nullptr;
    const auto source_storeys = value.context().source().storeys;
    std::vector<space_storey> storeys(source_storeys.begin(), source_storeys.end());
    std::ranges::sort(storeys, ordinal_less{}, &space_storey::id);
    return {
        std::string(value.context().source().digest),
        std::string(value.annotation_digest()),
        join(value.seating().placements, ';',
             [](const auto& p) {
                 const auto& pose = p.presentation;
                 return std::string(p.id) + "," + bits(pose.position.x) + "," + bits(pose.position.y) + "," +
                        bits(pose.position.z) + "," + bits(pose.yaw_radians) + "," + bits(pose.scale);
             }),
        join(value.seating().supports, ';', [](const auto& p) { return support_answer(p.id, p.answer.result); }),
        join(value.roofs().intent.roofs, ';',
             [](const auto& r) { return std::string(r.scope) + "," + std::string(r.kind) + "," + std::string(r.id); }),
        join(value.roofs().intent.links, ';',
             [](const auto& r) { return std::string(r.id) + "," + std::string(r.roof.id) + "," + bits(r.above_y); }),
        join(storeys, ';',
             [](const auto& s) { return std::string(s.id) + "," + std::string(s.instance.value_or("")); }),
        join(value.annotations().lights, ';',
             [](const auto& l) { return std::string(l.value.id) + "," + point(l.point) + "," + bits(l.value.radius); }),
        join(value.markers().markers, ';',
             [](const auto& m) {
                 return std::string(m.value->id) + "," + point(m.point) + "," + bits(m.yaw) + "," +
                        std::string(m.instance.value_or(""));
             }),
        join(value.markers().supports, ';', [](const auto& m) { return support_answer(m.id, m.answer.result); }),
        water ? join(water->bodies, ';', [](const auto& b) { return std::string(b.id) + "," + bits(b.surface_y); })
              : "-",
        water ? join(water->corners, ';',
                     [](const auto& w) { return std::string(w.id) + "," + join(w.points, ':', point); })
              : std::string{},
        join(value.paint_regions(), ';', [](const auto& p) { return p.target + "," + p.digest; }),
    };
}

template <typename T, typename... Other> T accepted(const std::variant<T, refusal, Other...>& row) {
    if (const auto* error = std::get_if<refusal>(&row))
        FAIL(refused(*error));
    return std::get<T>(row);
}

std::shared_ptr<const effective_context> initial_context(const std::shared_ptr<const map_root>& root,
                                                         std::string_view scene,
                                                         const std::shared_ptr<const map_lease>& native = {}) {
    const auto assets = accepted(verify_assets(source(*root, scene, "fixtures/map/prefab-instance-files.json")));
    effective_enumeration_options options;
    options.root_digest = "product-trace";
    if (native) {
        const auto& picture = native->picture();
        const auto root_digest = picture.root->native_digest();
        REQUIRE(std::holds_alternative<std::string>(root_digest));
        options.native_source = effective_source_identity{std::get<std::string>(root_digest), picture.snapshot_id};
        options.authored.geometry.surfaces = picture.root->surfaces();
        options.authored.geometry.patches.emplace();
        return accepted(build_effective_context(accepted(enumerate_effective_children(root, assets, options))));
    }
    return accepted(build_effective_context(accepted(enumerate_effective_children(root, assets, options))));
}

/// A building with a water body and a medium of its own. The public one with water stands unpacked.
std::string packed_water_root() {
    std::ifstream rows("fixtures/map/effective-children.tsv");
    std::string line;
    while (std::getline(rows, line) && !line.starts_with("authored-and-prefab-water\t")) {
    }
    std::string text(columns<6>(line, '\t')[3]);
    const auto add = [&](std::string_view before, std::string_view row) {
        const auto at = text.find(before);
        REQUIRE(at != std::string::npos);
        text.insert(at, row);
    };
    add(R"({"type":"Add","child":{"kind":"WaterBody")",
        R"({"type":"Add","child":{"kind":"WaterMedium","key":"steam"},"value":{"type":"WaterMedium",)"
        R"("key":{"kind":"WaterMedium","key":"steam"},"value":{"key":"steam","kind":"Water","wadeSpeedScale":1}}},)");
    add(R"({"child":{"kind":"WaterBody","key":"pool"},"worldId")",
        R"({"child":{"kind":"WaterMedium","key":"steam"},"worldId":"east/steam","numericId":null,"removed":false},)");
    return text;
}

constexpr std::string_view junk = "overwritten";

/// Child rows in memory of their own, so that a test can overwrite them as freed memory may be.
struct lent_rows {
    std::vector<prefab_child> rows;
    std::vector<topology_record> records;

    explicit lent_rows(std::span<effective_child> children) {
        rows.reserve(children.size());
        records.reserve(children.size());
        for (auto& child : children) {
            auto& row = rows.emplace_back(prefab_document::borrow_prefab_child(*child.payload));
            if (auto* record = std::get_if<prefab_record_child>(&row.value)) {
                auto view = record->envelope.data();
                view.records = {&records.emplace_back(view.records.front()), 1};
                record->envelope = retain_remapped_patch(view);
            }
            child.payload = &row;
        }
        // No public map gives a building's own surface the tags of a storey span.
        const auto tagged = std::ranges::find_if(
            rows, [](const auto& row) { return std::holds_alternative<prefab_surface_child>(row.value); });
        REQUIRE(tagged != rows.end());
        auto& surface = std::get<prefab_surface_child>(tagged->value);
        REQUIRE_FALSE(surface.patches.empty());
        surface.surface.indoor_span =
            prefab_indoor_span{"span", {"space", surface.patches.front().data().key}, 0, 4, {"attic", "loft"}};
    }

    void overwrite() {
        for (auto& row : rows) {
            std::visit(
                []<typename T>(T& value) {
                    if constexpr (requires { value.tags; })
                        std::ranges::fill(value.tags, junk);
                    if constexpr (requires { value.rooms; })
                        std::ranges::fill(value.rooms, prefab_reference{junk, junk, junk});
                    if constexpr (requires { value.groups; })
                        std::ranges::fill(value.groups, prefab_reference{junk, junk, junk});
                    if constexpr (std::is_same_v<T, prefab_surface_child>) {
                        if (auto& span = value.surface.indoor_span; span)
                            std::ranges::fill(span->domain_tags, junk);
                        for (auto& patch : value.patches)
                            patch = retain_remapped_patch({});
                    }
                },
                row.value);
            row = prefab_child{};
        }
        std::ranges::fill(records, topology_record{});
    }
};

/// What a finished product shows of its child rows, read again through its views.
std::vector<std::string> read_again(const effective_product& value) {
    const auto columns = answer(value);
    std::vector<std::string> parts(columns.begin(), columns.end());
    const auto text = [](std::string_view row) { return std::string(row); };
    parts.push_back(accepted(effective_annotations_digest(value.building_intent().view(), value.annotations().lights,
                                                          value.markers().markers)));
    const auto source = value.context().source();
    parts.push_back(join(source.patches, ';', [](const auto& row) {
        return std::string(row.patch->data().key.surface_id) + "," +
               hex_text(accepted(surface_patch_digest(*row.patch)));
    }));
    parts.push_back(join(value.seating().placements, ';', [&](const auto& row) {
        return text(row.kind) + "," + text(row.asset.value_or("")) + "," + join(row.tags, ',', text);
    }));
    if (const auto& water = value.annotations().water; water)
        parts.push_back(join(water->media, ';', [&](const auto& row) { return text(row.key); }));
    parts.push_back(join(source.surfaces, ';', [&](const auto& row) {
        return text(row.ground.id) + "," + (row.indoor ? join(row.indoor->domain_tags, ',', text) : std::string{});
    }));
    return parts;
}

void compare_products(bool seeded) {
    std::ifstream trace("fixtures/map/effective-products.tsv");
    REQUIRE(trace.good());
    std::size_t count = 0;
    for (std::string line; std::getline(trace, line);) {
        const auto fields = columns<4>(line, '\t');
        if (fields[0].starts_with("seed-") != seeded)
            continue;
        CAPTURE(fields[0]);
        const auto root = accepted(read_map_root(fields[2]));
        std::shared_ptr<const map_lease> native;
        if (fields[0].starts_with("tiled-")) {
            const auto folder = std::string("fixtures/map/maps/").append(fields[1]).append("/tiled");
            auto opened = open_map::from_folder(folder);
            REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
            native = std::make_shared<const map_lease>(std::get<std::unique_ptr<open_map>>(opened)->lease());
        }
        const auto context = initial_context(root, fields[1], native);
        const auto ground = native ? std::make_shared<const leased_ground>(native) : nullptr;
        const auto floors = ground ? ground->every_floor() : std::vector<const map_surface*>{};
        const auto result = build_effective_product(
            context,
            {.native = {ground, floors, true}, .limits = {}, .authored_water_present = root->water() != nullptr});
        if (const auto* error = std::get_if<refusal>(&result))
            CHECK(refused(*error) == fields[3]);
        else if (const auto* findings = std::get_if<findings_refusal>(&result))
            CHECK(refused(findings->first) == fields[3]);
        else if (const auto* capacity = std::get_if<paint_capacity_refusal>(&result))
            CHECK(refused(capacity->first) == fields[3]);
        else {
            REQUIRE_FALSE(fields[3].starts_with("E|"));
            const auto expected = columns<13>(fields[3], '|');
            const auto measured = answer(*std::get<std::shared_ptr<const effective_product>>(result));
            for (std::size_t index = 0; index < measured.size(); ++index) {
                CAPTURE(index);
                CHECK(measured[index] == expected[index]);
            }
        }
        ++count;
    }
    CHECK(count == (seeded ? 12 : 20));
}

} // namespace

TEST_CASE("effective products keep managed annotations digests and support results" *
          doctest::test_suite("map_effective_product")) {
    compare_products(false);
}

TEST_CASE("seeded annotation products retain exact managed values" *
          doctest::test_suite("map_effective_product_seeds")) {
    compare_products(true);
}

TEST_CASE("a seated context shares patch and storey storage while its poses and digest change" *
          doctest::test_suite("map_effective_product")) {
    const auto root = accepted(read_map_root(file("fixtures/map/maps/rooms/whole.json")));
    auto before = initial_context(root, "rooms");
    const auto original = before->source();
    REQUIRE_FALSE(original.surfaces.empty());
    REQUIRE_FALSE(original.patches.empty());
    auto transforms = before->enumeration().transforms;
    const auto id = original.surfaces.front().ground.id;
    const auto previous = original.surfaces.front().pose;
    const auto pose =
        std::ranges::find_if(transforms, [&](const auto& row) { return row.kind == "Surface" && row.owner_id == id; });
    if (pose == transforms.end())
        transforms.push_back({"Surface", id, {0, 3, 0, 0, 1}, {}});
    else
        pose->pose.y = 3;
    const auto after = accepted(rebuild_effective_context(before, transforms));
    const auto next = after->source();
    REQUIRE(next.surfaces.front().pose);
    CHECK(next.surfaces.front().pose.value_or(space_pose{}).y == 3);
    CHECK(bool(original.surfaces.front().pose) == bool(previous));
    if (previous)
        CHECK(original.surfaces.front().pose.value_or(space_pose{}).y == previous->y);
    CHECK(next.patches.data() == original.patches.data());
    CHECK(next.patches.front().patch == original.patches.front().patch);
    CHECK(next.patches.front().digest.data() == original.patches.front().digest.data());
    CHECK(next.storeys.data() == original.storeys.data());
    CHECK(next.digest != original.digest);
    before.reset();
    CHECK(next.surfaces.front().ground.id == id);
    CHECK(next.patches.front().patch->data().key.surface_id == original.patches.front().patch->data().key.surface_id);
}

TEST_CASE("a product reads nothing of the child rows that it was built from" *
          doctest::test_suite("map_effective_product")) {
    std::set<std::string> kinds;
    for (const std::string_view scene : {"rooms", "yard", "packed-implicit"}) {
        CAPTURE(scene);
        const auto path = std::string("fixtures/map/maps/").append(scene).append("/whole.json");
        const auto root = accepted(read_map_root(scene == "packed-implicit" ? packed_water_root() : file(path)));
        const auto enumeration = std::make_shared<effective_enumeration>(initial_context(root, scene)->enumeration());
        lent_rows lent(enumeration->children);
        for (const auto& child : enumeration->children)
            kinds.emplace(child.key.kind);
        const auto product = accepted(
            build_effective_product(accepted(build_effective_context(enumeration)),
                                    {.native = {}, .limits = {}, .authored_water_present = root->water() != nullptr}));
        const auto before = read_again(*product);
        lent.overwrite();
        const auto after = read_again(*product);
        for (std::size_t part = 0; part < before.size(); ++part) {
            CAPTURE(part);
            CHECK(after[part] == before[part]);
        }
        CHECK(before.back().find("attic,loft") != std::string::npos);
    }
    CHECK(kinds == std::set<std::string>{"Light", "Marker", "Placement", "Record", "RoofGroup", "RoofLink", "Storey",
                                         "Surface", "WaterBody", "WaterMedium"});
}

TEST_CASE("what a product keeps of its child rows stays charged until it is published" *
          doctest::test_suite("map_effective_product")) {
    const auto root = accepted(read_map_root(file("fixtures/map/maps/rooms/whole.json")));
    auto context = initial_context(root, "rooms");
    scene_acquisition_admission admission(scene_acquisition_limits{});
    auto rows = admission.begin();
    auto construction = rows.subscope();
    construction.reserve(scene_context_workspace(context->enumeration()));
    const auto product = accepted(build_effective_product(std::move(context), {.native = {},
                                                                               .limits = {},
                                                                               .authored_water_present = false,
                                                                               .construction = &construction,
                                                                               .product_rows = &rows}));
    CHECK(construction.bytes() == 0);
    CHECK(rows.bytes() >= scene_kept_geometry(product->context()));
}

TEST_CASE("a placement cannot seat on its own floor or a later unresolved provider" *
          doctest::test_suite("map_effective_product")) {
    std::ifstream trace("fixtures/map/effective-products.tsv");
    REQUIRE(trace.good());
    std::string line;
    while (std::getline(trace, line))
        if (line.starts_with("isolated-turned-seat\t"))
            break;
    REQUIRE(line.starts_with("isolated-turned-seat\t"));
    const auto fields = columns<4>(line, '\t');
    REQUIRE_FALSE(fields[3].starts_with("E|"));
    const auto root = accepted(read_map_root(fields[2]));
    const auto original = initial_context(root, fields[1]);
    const auto& initial = original->enumeration();
    const auto roof = std::ranges::find_if(
        initial.children, [](const auto& row) { return row.key.kind == "Placement" && row.key.key == "roof"; });
    REQUIRE(roof != initial.children.end());

    auto other = std::get<prefab_placement>(roof->payload->value);
    other.id = "z-provider";
    prefab_child other_payload{{"Placement", other.id}, other, {{0, 0, 0}, 0, 1}, {}, "Placement"};
    auto child = *roof;
    child.key = other_payload.key;
    child.payload = &other_payload;

    for (const auto provider : {std::string_view("roof"), other.id}) {
        auto enumeration = std::make_shared<effective_enumeration>(initial);
        enumeration->owners.push_back({{"Surface", "cave-floor"}, provider});
        if (provider == other.id) {
            enumeration->children.push_back(child);
            enumeration->transforms.push_back({"Placement", other.id, child.pose, {}});
        }
        const auto context = accepted(build_effective_context(std::move(enumeration)));
        const auto result = build_effective_product(context);
        REQUIRE(std::holds_alternative<refusal>(result));
        const auto& error = std::get<refusal>(result);
        CHECK(error.reason == refusal_reason::support_provider_height_missing);
        CHECK(error.placement_id().view() == "roof");
        CHECK(error.provider_placement_id().view() == provider);
    }
}

TEST_CASE("roof intent reads reservations from a merged multi-owner scene" *
          doctest::test_suite("map_effective_product")) {
    auto bytes = file("fixtures/map/maps/rooms/whole.json");
    constexpr std::string_view binding = R"("worldId": "west/roof")";
    const auto binding_at = bytes.find(binding);
    REQUIRE(binding_at != std::string::npos);
    const auto child_end = bytes.rfind('}', binding_at);
    REQUIRE(child_end != std::string::npos);
    const auto child_start = bytes.rfind('{', child_end);
    REQUIRE(child_start != std::string::npos);
    const auto insert_at = bytes.rfind('{', child_start - 1);
    REQUIRE(insert_at != std::string::npos);
    bytes.insert(insert_at, R"({"child":{"kind":"Placement","key":"retired-roof"},
                                "worldId":"west/retired-roof","numericId":null,"removed":true},)");
    auto opened = open_map::from_memory(bytes);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    auto map = std::get<std::unique_ptr<open_map>>(std::move(opened));
    const auto root = map->lease().picture().root;
    const auto assets = accepted(verify_assets(source(*root, "rooms")));
    const auto captured = scene_generation::capture(*map, assets);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    const auto generation = std::get<std::shared_ptr<const scene_generation>>(captured);
    constexpr std::array<std::string_view, 2> owners{"Prefab:west", "Prefab:east"};
    const auto selection = accepted(merge_scene_owners(generation, owners));

    const auto build = [&](effective_authored_rows authored) {
        authored.geometry = {};
        const auto* intent = root->building_intent();
        const auto defaults = intent ? std::span(intent->data().roofs) : std::span<const prefab_reference>{};
        const auto source_roofs = authored.roofs.value_or(defaults);
        std::vector<prefab_reference> roofs(source_roofs.begin(), source_roofs.end());
        roofs.push_back({"World", "Placement", "west/retired-roof"});
        authored.roofs = roofs;
        auto input = accepted(enumerate_effective_children(
            root, assets, {.root_digest = selection.root_digest, .authored = std::move(authored)}));
        return accepted(build_effective_product(accepted(build_effective_context(std::move(input)))));
    };
    const auto whole = build({});
    const auto merged = build(selection.authored);
    REQUIRE(whole->roofs().intent.roofs.size() == 2);
    CHECK(merged->annotation_digest() == whole->annotation_digest());
    CHECK(merged->context().source().digest == whole->context().source().digest);
}
