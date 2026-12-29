#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/map_text.hpp"
#include "worlddata/map/prefab_asset_admission.hpp"
#include "worlddata/map/prefab_child_set.hpp"
#include "worlddata/map/prefab_document_rules.hpp"
#include "worlddata/map/prefab_reconcile.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cstdint>
#include <ostream>
#include <string>

namespace {

using namespace map_prefab_inventory_trace;

std::int64_t count_field(std::string_view input) {
    std::int64_t value = 0;
    REQUIRE(parse_integer(input, value));
    return value;
}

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
        if (row[4].starts_with("aggregate:")) {
            const auto settings = clamped_substr(row[4], 10, row[4].size() - 10);
            const auto separator = settings.find(':');
            const auto placed = count_field(clamped_substr(settings, 0, separator));
            CHECK(describe(validate_prefab_document(
                      root, {.assets = &assets, .maximum_placed_implicit_children = placed})) == row[3]);
            if (separator != std::string_view::npos) {
                auto map = map_trace::opened(open_map::from_memory(row[2]));
                complete_map_expansion_options options;
                options.prefab_limits.maximum.children =
                    count_field(clamped_substr(settings, separator + 1, settings.size() - separator - 1));
                const auto expanded = expand_map_document(
                    map->lease(), std::get<std::shared_ptr<const verified_assets>>(result), options);
                CHECK(std::holds_alternative<complete_map_expansion>(expanded));
            }
            ++rows;
            continue;
        }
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

TEST_CASE("implicit children are admitted at their limit" * doctest::test_suite("map_prefab_instances")) {
    std::ifstream input("fixtures/map/prefab-instance.tsv");
    std::string line;
    while (std::getline(input, line) && !line.starts_with("implicit-support-record-light-binding\t")) {
    }
    REQUIRE(line.starts_with("implicit-support-record-light-binding\t"));
    const auto row = columns<5>(line, '\t');
    const auto parsed = read_map_root(row[2]);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& document = *std::get<std::shared_ptr<const map_root>>(parsed);
    const auto loaded = verify_assets(source(document, row[1], "fixtures/map/prefab-instance-files.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(loaded));
    const auto& assets = *std::get<std::shared_ptr<const verified_assets>>(loaded);
    const auto* prefab = assets.find_prefab("house");
    REQUIRE(prefab != nullptr);
    CHECK_FALSE(prefab_admission::validate_bound_asset(*prefab, assets, 5));
    CHECK(prefab_document::compute_child_set(*prefab, assets, {}, 5).implicit.size() == 5);

    const auto limit = [](const refusal& error) {
        CHECK(error.reason == refusal_reason::work_capacity_exceeded);
        CHECK(error.budget().view() == "MaxChildren");
        CHECK(error.actual_count() == 5);
        CHECK(error.limit() == 4);
    };
    const auto refused = prefab_admission::validate_bound_asset(*prefab, assets, 4);
    if (!refused) {
        FAIL("the implicit children exceed the supplied limit");
        return;
    }
    REQUIRE(std::holds_alternative<refusal>(*refused));
    limit(std::get<refusal>(*refused));
    try {
        (void)prefab_document::compute_child_set(*prefab, assets, {}, 4);
        FAIL("the implicit children exceed the supplied limit");
    } catch (const refusal_error& error) {
        limit(error.detail);
    }
}

TEST_CASE("an override hashes only its changed verified prefab child" * doctest::test_suite("map_prefab_instances")) {
    std::ifstream input("fixtures/map/prefab-instance.tsv");
    std::string line;
    while (std::getline(input, line) && !line.starts_with("transform-override\t")) {
    }
    REQUIRE(line.starts_with("transform-override\t"));
    const auto row = columns<5>(line, '\t');
    const auto parsed = read_map_root(row[2]);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& document = *std::get<std::shared_ptr<const map_root>>(parsed);
    const auto loaded = verify_assets(source(document, row[1], "fixtures/map/prefab-instance-files.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(loaded));
    const auto& assets = *std::get<std::shared_ptr<const verified_assets>>(loaded);
    const auto* prefab = assets.find_prefab("house");
    REQUIRE(prefab != nullptr);
    const auto* set = document.prefabs();
    REQUIRE(set != nullptr);
    const auto& overrides = set->data().instances.front().overrides;
    const auto facts = capture_prefab_definition(*prefab);
    auto reuse = reuse_prefab_children(*prefab, overrides, facts);
    prefab_reuse_work work;
    reuse.work = &work;
    const auto original = prefab_document::reconcile(prefab_document::ordered_prefab(*prefab), overrides);
    const auto cached = prefab_document::reconcile(prefab_document::ordered_prefab(*prefab), overrides, &reuse);
    CHECK(cached.effective_digests == original.effective_digests);
    CHECK(work.digests_written == 1);
    CHECK(work.forms_written == 1);
    CHECK(work.verdicts_checked == 1);
}

TEST_CASE("a captured child with its own pose hashes its reconciled form" *
          doctest::test_suite("map_prefab_instances")) {
    std::ifstream input("fixtures/map/prefab-instance.tsv");
    std::string line;
    while (std::getline(input, line) && !line.starts_with("captured-base\t")) {
    }
    REQUIRE(line.starts_with("captured-base\t"));
    const auto row = columns<5>(line, '\t');
    const auto parsed = read_map_root(row[2]);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    const auto& document = *std::get<std::shared_ptr<const map_root>>(parsed);
    const auto loaded = verify_assets(source(document, row[1], "fixtures/map/prefab-instance-files.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(loaded));
    const auto* loaded_prefab = std::get<std::shared_ptr<const verified_assets>>(loaded)->find_prefab("house");
    REQUIRE(loaded_prefab != nullptr);
    auto prefab = prefab_document::borrow_prefab(*loaded_prefab);
    REQUIRE_FALSE(prefab.materialized_attachments.empty());
    auto& capture = prefab.materialized_attachments.front();
    REQUIRE_FALSE(capture.children.empty());
    const auto& key = capture.children.front().child;
    const auto child = std::ranges::find_if(prefab.children, [&](const prefab_child& candidate) {
        return candidate.key.kind == key.kind && candidate.key.key == key.id;
    });
    REQUIRE(child != prefab.children.end());
    child->local_transform.position.x = 0.25F;
    const auto facts = capture_prefab_definition(prefab);
    capture.children.front().source_digest = facts.at({key.kind, key.id}).digest;
    const auto reuse = reuse_prefab_children(prefab, {}, facts);
    const auto canonical = prefab_document::reconcile(prefab_document::ordered_prefab(prefab), {});
    const auto cached = prefab_document::reconcile(prefab_document::ordered_prefab(prefab), {}, &reuse);
    CHECK(cached.source_digests == canonical.source_digests);
    CHECK(cached.effective_digests == canonical.effective_digests);
}

TEST_CASE("cached prefab forms admit all authored children against the collection limit" *
          doctest::test_suite("map_prefab_instances")) {
    const prefab_transform identity{{0, 0, 0}, 0, 1};
    const auto light = [&](std::string_view id) -> prefab_child {
        return {{"Light", id}, prefab_light{1, id, {}, {0, 0, 0}, {1, 1, 1}, 1, 1, false, {}}, identity, {}, "Light"};
    };
    prefab_asset asset{1, "pair", {}, {}, {}, {}};
    asset.children.push_back(light("first"));
    asset.children.push_back(light("second"));
    const auto facts = capture_prefab_definition(asset);
    const auto reuse = reuse_prefab_children(asset, {}, facts);
    prefab_wire::limits limits;
    limits.children = 2;
    REQUIRE_NOTHROW(require_prefab_asset_form(asset, &reuse, limits));
    limits.children = 1;
    for (const auto* cached : {static_cast<const prefab_reuse*>(nullptr), &reuse}) {
        try {
            require_prefab_asset_form(asset, cached, limits);
            FAIL("both authored children must be included in the collection limit");
        } catch (const refusal_error& failure) {
            CHECK(failure.detail.reason == refusal_reason::work_capacity_exceeded);
            CHECK(failure.detail.budget().view() == "Aggregate.children");
            CHECK(failure.detail.actual_count() == 2);
            CHECK(failure.detail.limit() == 1);
        }
    }
}

TEST_CASE("shared definitions retain the managed failure on a later instance" *
          doctest::test_suite("map_prefab_instance_seeds")) {
    compare_instances(true);
}
