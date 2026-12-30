#include "map_root_trace.hpp"
#include "map_verified_asset_cases.hpp"
#include "worlddata/map/prefab_asset_rules.hpp"
#include "worlddata/map/prefab_digest.hpp"
#include "worlddata/map/prefab_materialization.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <ostream>

namespace {

using namespace khaoz::worlddata::map;

std::string row(std::initializer_list<std::string_view> parts) {
    std::string output;
    for (const auto part : parts) {
        if (!output.empty())
            output.push_back('\t');
        output.append(part);
    }
    return output;
}

std::string error_row(std::string_view phase, const refusal& error) {
    return row({phase, map_root_trace::refusal_row(error)});
}

void append_asset(std::vector<std::string>& output, std::string_view resource_id, const prefab_asset& asset,
                  const verified_assets& verified, bool instance_sequence) {
    for (const auto& child : asset.children) {
        const auto digest = prefab_child_digest(child);
        REQUIRE(std::holds_alternative<std::string>(digest));
        output.push_back(row({"P", resource_id, child.key.kind, child.key.key, std::get<std::string>(digest)}));
    }
    for (const auto& attachment : asset.materialized_attachments)
        for (const auto& captured : attachment.children) {
            const auto digest =
                prefab_frame_digest(captured.source_digest, attachment.placement_frame, captured.owner_local_pose);
            REQUIRE(std::holds_alternative<std::string>(digest));
            output.push_back(row({"F", std::get<std::string>(digest)}));
        }
    CHECK_FALSE(validate_prefab_asset(asset, &verified));
    CHECK(verified.find_prefab(resource_id) == &asset);
    if (instance_sequence) {
        for (std::size_t instance = 0; instance < 8; ++instance) {
            const auto suppression =
                instance == 7 ? std::optional(std::span<const prefab_local_materialization>{}) : std::nullopt;
            if (auto failed = validate_prefab_asset(asset, &verified, suppression)) {
                output.push_back(row({"V", std::to_string(instance)}));
                if (const auto* error = std::get_if<refusal>(&*failed))
                    output.push_back(error_row("M", *error));
                else
                    output.push_back(error_row("M", std::get<findings_refusal>(*failed).first));
                break;
            }
        }
    }
    if (const auto error = validate_prefab_materializations(asset, verified))
        output.push_back(error_row("M", *error));
}

std::vector<std::string> answer(const map_verified_trace::scene_case& input) {
    const auto result = verify_assets(input.load());
    if (const auto* error = std::get_if<refusal>(&result))
        return {error_row("E", *error)};
    if (const auto* findings = std::get_if<findings_refusal>(&result))
        return {error_row("E", findings->first)};
    const auto& verified = *std::get<std::shared_ptr<const verified_assets>>(result);
    const auto& graph = verified.graph();
    std::vector<std::string> output{row({"H", graph.hash()})};
    for (std::size_t i = 0; i < graph.resource_count(); ++i) {
        const auto& resource = graph.resource_at(i).declaration();
        const auto& id = resource.reference.id;
        if (const auto* support = verified.find_support(id)) {
            std::string surfaces;
            for (const auto& surface : support->surfaces) {
                if (!surfaces.empty())
                    surfaces.push_back(',');
                surfaces.append(surface.id);
            }
            output.push_back(row({"S", id, surfaces}));
        }
        if (const auto* light = verified.find_light(id))
            output.push_back(row({"L", id, light->id}));
        if (resource.kind == asset_resource_kind::prefab) {
            const auto* asset = verified.find_prefab(id);
            REQUIRE(asset != nullptr);
            append_asset(output, id, *asset, verified, input.name.ends_with("/cache-suppression"));
        }
    }
    return output;
}

void compare(std::string_view group) {
    std::size_t cases = 0;
    map_verified_trace::visit([&](const auto& input) {
        if (input.group != group)
            return true;
        ++cases;
        CAPTURE(input.name);
        const auto actual = answer(input);
        CHECK(actual.size() == input.expected.size());
        for (std::size_t i = 0; i < std::min(actual.size(), input.expected.size()); ++i) {
            CAPTURE(i);
            CHECK(actual[i] == input.expected[i]);
        }
        return true;
    });
    CHECK(cases != 0);
}

} // namespace

TEST_CASE("verified closures match managed public scenes and directed refusals" *
          doctest::test_suite("map_verified_assets")) {
    compare("directed");
}

TEST_CASE("seeded prefab closures match managed captures, pins and first refusals" *
          doctest::test_suite("map_verified_asset_seeds")) {
    compare("seeds");
}
