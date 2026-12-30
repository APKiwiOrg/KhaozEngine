#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>

#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;

constexpr std::string_view empty_manifest = R"({"payloadVersion":1,"assets":[],"resources":[]})";

std::span<const std::byte> bytes(std::string_view text) noexcept { return std::as_bytes(std::span(text)); }

} // namespace

TEST_CASE("asset request limits admit the boundary and refuse before retaining excess work" *
          doctest::test_suite("map_asset_graph")) {
    const auto hash = hex_text(sha256(bytes(empty_manifest)));
    const std::array<std::optional<asset_reference_input>, 1> roots{{asset_reference_input{"root", "path", hash, 1}}};
    asset_requests exact(roots, {1, 1, empty_manifest.size()});
    REQUIRE(exact.requests().size() == 1);
    CHECK(exact.requests().front().kind == asset_resource_kind::manifest);
    exact.answer(bytes(empty_manifest));
    REQUIRE(exact.graph());

    for (const auto& [budget, limits] : std::array{
             std::pair{"AssetRounds", asset_request_limits{0, 1, empty_manifest.size()}},
             std::pair{"AssetEntries", asset_request_limits{1, 0, empty_manifest.size()}},
             std::pair{"AssetBytes", asset_request_limits{1, 1, empty_manifest.size() - 1}},
         }) {
        CAPTURE(budget);
        asset_requests excess(roots, limits);
        if (!excess.requests().empty())
            excess.answer(bytes(empty_manifest));
        CHECK(excess.requests().empty());
        CHECK_FALSE(excess.graph());
        REQUIRE(excess.failure());
        const auto& error = *excess.failure();
        CHECK(error.reason == refusal_reason::work_capacity_exceeded);
        CHECK(error.budget().view() == budget);
        if (std::string_view(budget) == "AssetBytes") {
            CHECK(error.actual_byte_count() == static_cast<std::int64_t>(empty_manifest.size()));
            CHECK(error.limit() == static_cast<std::int64_t>(empty_manifest.size() - 1));
        } else {
            CHECK(error.actual_count() == 1);
            CHECK(error.limit() == 0);
        }
    }
}

TEST_CASE("payloads that are decoded later survive source buffer reuse and the others are only counted" *
          doctest::test_suite("map_asset_graph")) {
    struct leaf {
        std::string_view id;
        std::string_view kind;
        bool held = false;
    };
    constexpr std::array leaves{
        leaf{"a", "Mesh"},
        leaf{"b", "Material"},
        leaf{"c", "Collider", true},
        leaf{"d", "Selection", true},
        leaf{"e", "Surface", true},
        leaf{"f", "Light", true},
        leaf{"g", "Lod"},
        leaf{"h", "Prefab", true},
        leaf{"i", "Manifest"},
    };
    const auto body = [](const leaf& row) {
        return row.kind == "Manifest" ? std::string(empty_manifest) : "payload of " + std::string(row.id);
    };
    std::string manifest = R"({"payloadVersion":1,"assets":[],"resources":[)";
    for (const auto& row : leaves) {
        if (row.id != leaves.front().id)
            manifest += ',';
        manifest.append(R"({"reference":{"id":")").append(row.id).append(R"(","path":")").append(row.id);
        manifest.append(R"(","sha256":")").append(hex_text(sha256(bytes(body(row)))));
        manifest.append(R"(","payloadVersion":1},"kind":")").append(row.kind).append(R"(","dependencies":[]})");
    }
    manifest += "]}";
    const auto hash = hex_text(sha256(bytes(manifest)));
    const std::array<std::optional<asset_reference_input>, 1> roots{{asset_reference_input{"root", "path", hash, 1}}};
    std::shared_ptr<const asset_graph> graph;
    {
        asset_requests requests(roots);
        std::string source = manifest;
        requests.answer(bytes(source));
        for (const auto& row : leaves) {
            source = body(row);
            REQUIRE(requests.requests().size() == 1);
            CHECK(requests.requests().front().reference->id == row.id);
            requests.answer(bytes(source));
        }
        graph = requests.graph();
        REQUIRE(graph);
        source.assign(source.size(), 'x');
    }
    CHECK(graph->roots().front()->id == "root");
    const auto* root = graph->find_resource("root");
    REQUIRE(root);
    CHECK(root->payload().empty());
    CHECK(root->byte_count() == manifest.size());
    for (const auto& row : leaves) {
        CAPTURE(row.kind);
        const auto* resource = graph->find_resource(row.id);
        REQUIRE(resource);
        const auto expected = body(row);
        CHECK(resource->byte_count() == expected.size());
        if (row.held)
            CHECK(std::ranges::equal(resource->payload(), bytes(expected)));
        else
            CHECK(resource->payload().empty());
    }
}

TEST_CASE("asset budgets accumulate between manifest and leaf reads" * doctest::test_suite("map_asset_graph")) {
    constexpr std::string_view leaf = "leaf";
    const auto leaf_hash = hex_text(sha256(bytes(leaf)));
    const auto manifest =
        std::string(
            R"({"payloadVersion":1,"assets":[],"resources":[{"reference":{"id":"leaf","path":"leaf","sha256":")")
            .append(leaf_hash)
            .append(R"(","payloadVersion":1},"kind":"Mesh","dependencies":[]}]})");
    const auto manifest_hash = hex_text(sha256(bytes(manifest)));
    const std::array<std::optional<asset_reference_input>, 1> roots{
        {asset_reference_input{"root", "path", manifest_hash, 1}}};

    asset_requests entry_bound(roots, {.entries = 1});
    entry_bound.answer(bytes(manifest));
    REQUIRE(entry_bound.failure());
    CHECK(entry_bound.failure()->budget().view() == "AssetEntries");
    CHECK(entry_bound.failure()->actual_count() == 2);
    CHECK(entry_bound.requests().empty());

    asset_requests round_bound(roots, {.rounds = 1});
    round_bound.answer(bytes(manifest));
    REQUIRE(round_bound.failure());
    CHECK(round_bound.failure()->budget().view() == "AssetRounds");
    CHECK(round_bound.failure()->actual_count() == 2);
    CHECK(round_bound.failure()->resource_id().view() == "leaf");
    CHECK(round_bound.requests().empty());

    const auto total = manifest.size() + leaf.size();
    asset_requests byte_bound(roots, {.bytes = total - 1});
    byte_bound.answer(bytes(manifest));
    REQUIRE(byte_bound.requests().size() == 1);
    CHECK(byte_bound.requests().front().reference->id == "leaf");
    CHECK(byte_bound.requests().front().kind == asset_resource_kind::mesh);
    byte_bound.answer(bytes(leaf));
    REQUIRE(byte_bound.failure());
    CHECK(byte_bound.failure()->budget().view() == "AssetBytes");
    CHECK(byte_bound.failure()->actual_byte_count() == static_cast<std::int64_t>(total));
    CHECK_FALSE(byte_bound.graph());
}
