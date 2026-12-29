#include "common/fp_scope.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/annotation_rules.hpp"
#include "worlddata/map/prefab_asset_rules.hpp"
#include "worlddata/map/prefab_asset_targets.hpp"
#include "worlddata/map/prefab_child_codec.hpp"
#include "worlddata/map/prefab_child_rules.hpp"
#include "worlddata/map/prefab_slots.hpp"
#include "worlddata/map/refusal_error.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <ostream>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;

void edit_child(prefab_child& child, std::string_view edit) {
    constexpr float infinity = std::numeric_limits<float>::infinity();
    if (edit == "-")
        return;
    if (edit == "key-enum")
        child.key.kind = "37";
    else if (edit == "local-position")
        child.local_transform = {{infinity, infinity, 0}, infinity, 0};
    else if (edit == "local-yaw") {
        child.local_transform.yaw_radians = infinity;
        child.local_transform.scale = 0;
    } else if (edit == "placement-position") {
        auto& placement = std::get<prefab_placement>(child.value);
        placement.y = infinity;
        placement.scale = 0;
    } else if (edit == "numeric-id")
        std::get<prefab_placement>(child.value).numeric_id = 7;
    else if (edit == "null-tag")
        std::get<prefab_placement>(child.value).tags.emplace_back();
    else if (edit == "missing-water")
        std::get<prefab_water_child>(child.value).water.reset();
    else if (edit == "roof-height")
        std::get<prefab_roof_link>(child.value).above_y = infinity;
    else if (auto* light = std::get_if<prefab_light>(&child.value)) {
        if (edit == "light-position") {
            light->position = {0, infinity, infinity};
            light->colour = {infinity, 0, 0};
        } else if (edit == "light-colour")
            light->colour = {0, 0, infinity};
        else if (edit == "owner-enums")
            light->owner = prefab_reference{"7", "37", "subject"};
        else if (edit == "sphere-infinite" || edit == "shadow-enum") {
            auto& exclusion = light->shadow_exclusion;
            if (exclusion) {
                if (edit == "sphere-infinite")
                    exclusion->radius = infinity;
                else
                    exclusion->kind = "7";
            } else {
                FAIL("Shadow edit requires a shadow exclusion");
            }
        } else
            FAIL("Unknown light edit");
    } else {
        auto& marker = std::get<prefab_marker>(child.value);
        if (edit == "marker-findings") {
            marker.position = {infinity, -0.0F, infinity};
            marker.yaw_radians = infinity;
            marker.tags = {"tag", {}, {}};
        } else if (edit == "marker-y")
            marker.position.y = infinity;
        else if (edit == "negative-zero")
            marker.position.y = -0.0F;
        else if (edit == "height-enum")
            marker.height_mode = "7";
        else if (edit == "binding-height") {
            auto& binding = marker.support_binding;
            if (binding) {
                binding->reference_y = infinity;
                binding->search_below = -1;
            } else {
                FAIL("Binding edit requires a support binding");
            }
        } else if (edit == "binding-enum")
            marker.support_binding = prefab_marker_binding{"7", {}, 0, 0, 0};
        else
            FAIL("Unknown marker edit");
    }
}

std::string render(const std::optional<refusal>& error) { return error ? map_root_trace::refusal_row(*error) : "ok"; }

std::string render(const findings_refusal& errors) {
    REQUIRE_FALSE(errors.all.empty());
    auto output = map_root_trace::refusal_row(errors.first);
    for (const auto& error : errors.all)
        output.append("!").append(map_root_trace::refusal_row(error));
    return output;
}

struct rule_case {
    std::string_view mode;
    std::string_view edit;
    std::string_view input;
};

std::string answer(rule_case row) {
    try {
        if (row.mode == "asset") {
            const auto read = read_prefab_asset_for_validation({row.input, "trace"});
            if (const auto* error = std::get_if<refusal>(&read))
                return map_root_trace::refusal_row(*error);
            const auto& asset = *std::get<std::unique_ptr<const payload_file<prefab_asset>>>(read);
            if (const auto error = validate_prefab_asset(asset.data())) {
                if (const auto* findings = std::get_if<findings_refusal>(&*error))
                    return render(*findings);
                return map_root_trace::refusal_row(std::get<refusal>(*error));
            }
            return "ok";
        }
        const khaoz::fp::FpScope scope;
        prefab_wire::texts strings;
        prefab_wire::dto_reading reading{scope, strings};
        const auto root = json_value::document(row.input);
        prefab_wire::preflight(root);
        prefab_wire::converter<prefab_child>::require(root, "$");
        auto child = prefab_wire::converter<prefab_child>::read(reading, root, "$");
        edit_child(child, row.edit);
        if (row.mode == "marker") {
            const auto error = validate_marker(std::get<prefab_marker>(child.value));
            return error ? render(*error) : "ok";
        }
        if (row.mode == "light")
            return render(validate_light(std::get<prefab_light>(child.value)));
        if (row.mode == "shadow") {
            const auto& light = std::get<prefab_light>(child.value);
            REQUIRE(light.shadow_exclusion.has_value());
            return render(validate_light_shadow_exclusion(light.shadow_exclusion.value_or(prefab_shadow_exclusion{}),
                                                          light.owner.has_value()));
        }
        if (auto error = validate_prefab_child(child)) {
            if (const auto* findings = std::get_if<findings_refusal>(&*error))
                return render(*findings);
            return map_root_trace::refusal_row(std::get<refusal>(*error));
        }
        if (auto error = validate_prefab_slot_targets(child))
            return render(error);
        return render(validate_prefab_slots(child, {}));
    } catch (const refusal_error& error) {
        return map_root_trace::refusal_row(error.detail);
    }
}

void compare(const char* path) {
    std::ifstream file(path);
    REQUIRE(file.good());
    std::size_t cases = 0;
    for (std::string row; std::getline(file, row); ++cases) {
        if (!row.empty() && row.back() == '\r')
            row.pop_back();
        const std::string_view line(row);
        std::array<std::string_view, 5> cells{};
        std::size_t start = 0;
        for (std::size_t i = 0; i + 1 < cells.size(); ++i) {
            const auto end = line.find('\t', start);
            REQUIRE(end != std::string_view::npos);
            cells[i] = line.substr(start, end - start);
            start = end + 1;
        }
        cells.back() = line.substr(start);
        CAPTURE(cells[0]);
        CHECK(answer({cells[1], cells[2], cells[3]}) == cells[4]);
    }
    CHECK(cases > 0);
}

} // namespace

TEST_CASE("prefab children, lights, markers and roofs preserve managed refusals and finding order" *
          doctest::test_suite("map_prefab_child_rules")) {
    compare("fixtures/map/prefab-child-rules.tsv");
}

TEST_CASE("implicit owner lookup ignores separators outside candidate lengths" *
          doctest::test_suite("map_prefab_child_rules")) {
    for (const std::size_t components : {32, 64}) {
        CAPTURE(components);
        std::string placement_id;
        for (std::size_t i = 0; i < components; ++i)
            placement_id += "segment/";
        placement_id += "placement";
        auto query = placement_id;
        query.back() = 'd';
        for (std::size_t i = 0; i < components; ++i)
            query += "/segment";
        query += "/record";

        prefab_placement placement{};
        placement.id = placement_id;
        placement.scale = 1.0F;
        const prefab_child definition{{"Placement", placement_id}, placement, {}, {}, "placement"};
        const prefab_definition_index definitions{{{"Placement", placement_id}, &definition}};
        prefab_owner_lookup_work work;
        const prefab_asset_targets targets(definitions, nullptr, {}, &work);
        CHECK_FALSE(targets.has({"Record", query}));
        CHECK(work.prefix_bytes == placement_id.size());
    }
}

TEST_CASE("an implicit owner lookup searches a group of equal-length placement IDs" *
          doctest::test_suite("map_prefab_child_rules")) {
    std::array<std::string, 64> ids;
    std::array<prefab_child, ids.size()> children{};
    for (std::size_t i = 0; i < ids.size(); ++i) {
        ids[i] = "placement";
        ids[i] += static_cast<char>('a' + i / 26U);
        ids[i] += static_cast<char>('a' + i % 26U);
        children[i].key = {"Placement", ids[i]};
        std::get<prefab_placement>(children[i].value).id = ids[i];
    }
    const auto definitions = index_prefab_definitions(children);
    prefab_owner_lookup_work work;
    const prefab_asset_targets targets(definitions, nullptr, {}, &work);
    CHECK_FALSE(targets.has({"Record", "placementzz/resource/item"}));
    CHECK(work.prefix_bytes <= ids.front().size() * std::bit_width(ids.size()));
}

TEST_CASE("implicit owner lookup probes the captured attachments without a walk" *
          doctest::test_suite("map_prefab_child_rules")) {
    const prefab_child child{{"Placement", "owner"}, prefab_placement{}, {}, {}, "placement"};
    const auto definitions = index_prefab_definitions(std::span{&child, 1});
    for (const auto captures : {128U, 256U}) {
        CAPTURE(captures);
        std::vector<std::string> ids;
        ids.reserve(captures);
        for (unsigned i = 0; i < captures; ++i)
            ids.push_back("captured-" + std::to_string(i));
        std::vector<prefab_local_materialization> suppressed;
        suppressed.reserve(ids.size());
        for (const auto& id : ids)
            suppressed.push_back({{"Local", "Placement", "owner"}, id, {}, "Support", {}, {}});
        prefab_owner_lookup_work work;
        const prefab_asset_targets targets(definitions, nullptr, suppressed, &work);
        work.suppression_probes = 0;
        CHECK(targets.has({"Record", "owner/uncaptured/item"}));
        CHECK_FALSE(targets.has({"Record", "owner/captured-99/item"}));
        CHECK(work.suppression_probes <= 6U * std::bit_width(captures));
    }
}

TEST_CASE("seeded child damages preserve managed refusals" * doctest::test_suite("map_prefab_child_rule_seeds")) {
    compare("fixtures/map/prefab-child-rule-seeds.tsv");
}
