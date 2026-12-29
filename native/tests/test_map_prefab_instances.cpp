#include "map_prefab_inventory_trace.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/prefab_reconcile.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <cstdint>
#include <ostream>
#include <string>

namespace {

using namespace map_prefab_inventory_trace;

std::string describe(const std::optional<prefab_child_refusal>& result) {
    if (!result)
        return "ok";
    if (const auto* single = std::get_if<refusal>(&*result))
        return map_root_trace::refusal_row(*single);
    const auto& findings = std::get<findings_refusal>(*result);
    REQUIRE_FALSE(findings.all.empty());
    CHECK(map_root_trace::refusal_row(findings.first) == map_root_trace::refusal_row(findings.all.front()));
    std::string text;
    for (const auto& finding : findings.all) {
        if (!text.empty())
            text.push_back('!');
        text += map_root_trace::refusal_row(finding);
    }
    return text;
}

std::string frame_witness(const prefab_set_block& set, const verified_assets& assets) {
    std::string text;
    bool next_instance = false;
    for (const auto& instance : set.data().instances) {
        if (instance.removed)
            continue;
        const auto* base = assets.find_prefab(instance.resource_id);
        REQUIRE(base != nullptr);
        if (base == nullptr)
            continue;
        const auto reconciled = prefab_document::reconcile(prefab_document::ordered_prefab(*base), instance.overrides);
        if (std::exchange(next_instance, true))
            text.push_back('/');
        bool next_child = false;
        for (const auto& child : reconciled.effective.children) {
            if (std::exchange(next_child, true))
                text.push_back(',');
            const prefab_document::definition_id key{child.key.kind, child.key.key};
            text.append(child.key.kind)
                .append("~")
                .append(child.key.key)
                .append(reconciled.removed.contains(key) ? "~1~" : "~0~")
                .append(reconciled.effective_digests.at(key));
        }
        bool next_capture = false;
        for (const auto& capture : reconciled.effective.materialized_attachments) {
            text.push_back(std::exchange(next_capture, true) ? ',' : ';');
            text.append(capture.placement.id).append("~").append(capture.kind).append("~").append(capture.resource_id);
            text.push_back('~');
            const auto& frame = capture.placement_frame;
            bool next_axis = false;
            for (auto value : {frame.x, frame.y, frame.z, frame.yaw_radians, frame.scale}) {
                if (std::exchange(next_axis, true))
                    text.push_back(':');
                text.append(std::to_string(std::bit_cast<std::int64_t>(value)));
            }
        }
    }
    return text;
}

void compare_instances(bool repeated) {
    std::ifstream input("fixtures/map/prefab-instance.tsv");
    REQUIRE(input.good());
    std::size_t rows = 0;
    std::string line;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<5>(line, '\t');
        if (row[0].starts_with("repeated-") != repeated)
            continue;
        CAPTURE(row[0]);
        const auto parsed = read_map_root(row[2]);
        if (const auto* error = std::get_if<refusal>(&parsed))
            FAIL(map_root_trace::refusal_row(*error));
        const auto& root = *std::get<std::shared_ptr<const map_root>>(parsed);
        const auto graph = source(root, row[1], "fixtures/map/prefab-instance-files.json");
        const auto result = verify_assets(graph);
        if (row[4] == "verification") {
            if (const auto* error = std::get_if<refusal>(&result)) {
                CHECK(map_root_trace::refusal_row(*error) == row[3]);
            } else if (const auto* findings = std::get_if<findings_refusal>(&result)) {
                CHECK(describe(prefab_child_refusal(*findings)) == row[3]);
            } else {
                FAIL("the asset should be refused during verification");
            }
            ++rows;
            continue;
        }
        if (const auto* error = std::get_if<refusal>(&result))
            FAIL(map_root_trace::refusal_row(*error));
        if (const auto* errors = std::get_if<findings_refusal>(&result))
            FAIL(map_root_trace::refusal_row(errors->first));
        const auto& assets = *std::get<std::shared_ptr<const verified_assets>>(result);
        const auto verdict = describe(validate_prefab_document(root, {&assets, false}));
        CHECK(verdict == row[3]);
        if (verdict == "ok" && root.prefabs() != nullptr && row[4] != "-")
            CHECK(frame_witness(*root.prefabs(), assets) == row[4]);
        if (row[0] == "effective-marker-collisions")
            CHECK_FALSE(validate_prefab_document(root, {&assets, true}).has_value());
        ++rows;
    }
    CHECK(rows > 0);
}

} // namespace

TEST_CASE("verified prefab bindings, captured frames and marker findings match the managed document" *
          doctest::test_suite("map_prefab_instances")) {
    compare_instances(false);
}

TEST_CASE("shared definitions retain the managed failure on a later instance" *
          doctest::test_suite("map_prefab_instance_seeds")) {
    compare_instances(true);
}
