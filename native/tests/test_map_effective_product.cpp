#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/building_intent.hpp"
#include "worlddata/map/effective_product.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/prefab_reconcile.hpp"
#include "worlddata/map/prefab_reference_edit.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_merge.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <fstream>
#include <iomanip>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>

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
    const auto assets = accepted(verify_assets(source(*root, scene)));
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
        const auto result = build_effective_product(
            context, {.native = native, .limits = {}, .authored_water_present = root->water() != nullptr});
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

TEST_CASE("a context reads nothing of the child rows that it was built from" *
          doctest::test_suite("map_effective_product")) {
    const auto root = accepted(read_map_root(file("fixtures/map/maps/rooms/whole.json")));
    const auto enumeration = std::make_shared<effective_enumeration>(initial_context(root, "rooms")->enumeration());
    const auto child =
        std::ranges::find(enumeration->children, "Surface", [](const auto& row) { return row.key.kind; });
    REQUIRE(child != enumeration->children.end());
    auto row = prefab_document::borrow_prefab_child(*child->payload);
    auto& value = std::get<prefab_surface_child>(row.value);
    REQUIRE_FALSE(value.patches.empty());
    auto& span = value.surface.indoor_span.emplace(
        prefab_indoor_span{"span", {"space", value.patches.front().data().key}, 0, 4, {"attic", "loft"}});
    child->payload = &row;
    const auto context = accepted(build_effective_context(enumeration));

    std::ranges::fill(span.domain_tags, std::string_view("overwritten"));
    for (auto& patch : value.patches)
        patch = retain_remapped_patch({});
    const auto view = context->source();
    const auto surface =
        std::ranges::find(view.surfaces, value.surface.id, [](const auto& entry) { return entry.ground.id; });
    REQUIRE(surface != view.surfaces.end());
    REQUIRE(surface->indoor.has_value());
    CHECK(join(filled(surface->indoor).domain_tags, ',', [](auto tag) { return std::string(tag); }) == "attic,loft");
    for (const auto& entry : view.patches) {
        CAPTURE(entry.digest);
        const auto digest = surface_patch_digest(*entry.patch);
        REQUIRE(std::holds_alternative<khaoz::worlddata::digest256>(digest));
        CHECK(hex_text(std::get<khaoz::worlddata::digest256>(digest)) == entry.digest);
    }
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
