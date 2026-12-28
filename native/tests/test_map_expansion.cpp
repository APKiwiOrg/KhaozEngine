#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {

using namespace map_prefab_inventory_trace;

auto open_scene(std::string_view label, bool tiled) {
    const auto dir = std::string("fixtures/map/maps/").append(label);
    auto opened = tiled ? open_map::from_folder(dir + "/tiled") : open_map::from_file(dir + "/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    return std::move(std::get<std::unique_ptr<open_map>>(opened));
}

auto verify_scene_assets(const map_root& root, std::string_view label) {
    auto assets = verify_assets(source(root, label));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    return std::move(std::get<std::shared_ptr<const verified_assets>>(assets));
}

const refusal* first(const complete_map_expansion_result& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        return error;
    if (const auto* error = std::get_if<findings_refusal>(&result))
        return &error->first;
    if (const auto* error = std::get_if<paint_capacity_refusal>(&result))
        return &error->first;
    return nullptr;
}

} // namespace

TEST_CASE("complete map expansion matches managed identities in each storage form" *
          doctest::test_suite("map_expansion")) {
    std::ifstream trace("fixtures/map/complete-expansion.tsv");
    REQUIRE(trace.good());
    std::size_t count = 0;
    for (std::string line; std::getline(trace, line);) {
        const auto row = columns<6>(line, '\t');
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        const auto map = open_scene(row[0], row[1] != "whole");
        auto lease = map->lease();
        auto assets = verify_scene_assets(*lease.picture().root, row[0]);
        complete_map_expansion_options request;
        request.partial = row[1] == "tiled";
        const auto expanded = expand_map_document(std::move(lease), std::move(assets), request);
        if (const auto* error = std::get_if<refusal>(&expanded)) {
            CHECK(row[2] == "E");
            CHECK(std::to_string(static_cast<unsigned>(error->reason)) == row[3]);
            CHECK(error->document_id().view() == row[4]);
            CHECK(error->operation().view() == row[5]);
        } else {
            REQUIRE(std::holds_alternative<complete_map_expansion>(expanded));
            const auto& answer = std::get<complete_map_expansion>(expanded);
            CHECK(answer.product->context().source().digest == row[2]);
            CHECK(answer.product->annotation_digest() == row[3]);
            CHECK(answer.closure_hash == row[4]);
            CHECK(answer.source_fingerprint.value_or("-") == row[5]);
        }
        ++count;
    }
    CHECK(count == 15);
}

TEST_CASE("complete expansion preflight runs before partial document refusal" * doctest::test_suite("map_expansion")) {
    const auto map = open_scene("shore", true);
    const auto lease = map->lease();
    const auto assets = verify_scene_assets(*lease.picture().root, "shore");
    complete_map_expansion_options request;
    request.partial = true;
    request.prefab_limits.maximum.payload_bytes = 0;
    const auto limited = expand_map_document(map->lease(), assets, request);
    REQUIRE(std::holds_alternative<refusal>(limited));
    const auto& capacity = std::get<refusal>(limited);
    CHECK(capacity.reason == refusal_reason::work_capacity_exceeded);
    CHECK(capacity.budget().view() == "MaxPayloadBytes");
    CHECK(capacity.limit() == 0);
    request.prefab_limits = {};
    const auto partial = expand_map_document(map->lease(), assets, request);
    REQUIRE(std::holds_alternative<refusal>(partial));
    const auto& error = std::get<refusal>(partial);
    CHECK(error.reason == refusal_reason::complete_document_required);
    CHECK(error.document_id().view() == lease.picture().root->id().value_or(""));
    CHECK(error.operation().view() == "Expand");
}

TEST_CASE("the first failed complete expansion stage preserves the managed refusal" *
          doctest::test_suite("map_expansion")) {
    std::ifstream trace("fixtures/map/complete-expansion-refusals.tsv");
    REQUIRE(trace.good());
    std::size_t count = 0;
    for (std::string line; std::getline(trace, line);) {
        const auto row = columns<11>(line, '\t');
        CAPTURE(row[0]);
        auto opened = open_map::from_memory(row[2]);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
        auto assets = verify_scene_assets(*lease.picture().root, row[1]);
        complete_map_expansion_options request;
        if (row[0] == "preflight-before-ownership")
            request.prefab_limits.maximum.payload_bytes = 0;
        const auto expanded = expand_map_document(std::move(lease), std::move(assets), request);
        const auto* error = first(expanded);
        REQUIRE(error != nullptr);
        CHECK(std::to_string(static_cast<unsigned>(error->reason)) == row[3]);
        CHECK(error->field_path().view() == row[4]);
        CHECK(error->budget().view() == row[5]);
        CHECK((error->has(refusal_field::actual_count) ? std::to_string(error->actual_count()) : "") == row[6]);
        CHECK((error->has(refusal_field::limit) ? std::to_string(error->limit()) : "") == row[7]);
        CHECK(error->placement_id().view() == row[8]);
        CHECK(error->layer_id().view() == row[9]);
        CHECK((error->has(refusal_field::surface_id) ? error->surface_id().view() : "-") == row[10]);
        ++count;
    }
    CHECK(count == 7);
}
