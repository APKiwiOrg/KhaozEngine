#include "common/fp_scope.hpp"
#include "worlddata/map/prefab_child_codec.hpp"
#include "worlddata/map/prefab_remap.hpp"
#include "worlddata/map/prefab_slots.hpp"
#include "worlddata/map/support_children.hpp"

#include <doctest/doctest.h>

#include <fstream>
#include <map>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

std::vector<std::string_view> fields(std::string_view input, char separator) {
    std::vector<std::string_view> result;
    for (auto end = input.find(separator); end != std::string_view::npos; end = input.find(separator)) {
        result.push_back(input.substr(0, end));
        input.remove_prefix(end + 1);
    }
    result.push_back(input);
    return result;
}

std::string hex(std::string_view value) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result;
    result.reserve(2 * value.size());
    for (unsigned char byte : value) {
        const auto bits = static_cast<unsigned int>(byte);
        result.push_back(digits[bits >> 4u]);
        result.push_back(digits[bits & 15u]);
    }
    return result;
}

struct bindings {
    std::map<std::pair<std::string_view, std::string_view>, std::string_view> values;

    explicit bindings(std::string_view input) {
        for (const auto row : fields(input, '|')) {
            const auto parts = fields(row, '~');
            REQUIRE(parts.size() == 3);
            values.try_emplace({parts[0], parts[1]}, parts[2]);
        }
    }

    prefab_world_bindings view() const noexcept {
        return {this, [](const void* context, prefab_child_key key) noexcept -> std::optional<std::string_view> {
                    const auto& table = static_cast<const bindings*>(context)->values;
                    const auto entry = table.find({key.kind, key.key});
                    return entry == table.end() ? std::nullopt : std::optional(entry->second);
                }};
    }
};

prefab_child read_fixture_child(prefab_wire::dto_reading& reading, std::string_view source) {
    const auto root = json_value::document(source);
    prefab_wire::preflight(root);
    prefab_wire::converter<prefab_child>::require(root, "$");
    return prefab_wire::converter<prefab_child>::read(reading, root, "$");
}

struct remap_case {
    std::string_view mode;
    std::string_view source;
    std::string_view keys;
};

constexpr patch_key_view slot_floor{"floor", 1, -1};
constexpr patch_key_view slot_alias{"floor", -5, 9};
constexpr prefab_transform slot_pose{{1, -2, 3}, 0.5F, 2};

std::optional<refusal> check_slots(const remap_case& row) {
    const prefab_slot_targets targets{
        &row.mode,
        [](const void*, prefab_child_key key) noexcept {
            return (key.kind == "Record" && key.key == "target") || (key.kind == "Surface" && key.key == "floor");
        },
        [](const void* context, patch_key_view key) noexcept {
            return key == slot_floor ||
                   (key == slot_alias && *static_cast<const std::string_view*>(context) != "slots-missing-patch");
        },
        [](const void* context, std::string_view) noexcept -> std::optional<patch_key_view> {
            const auto test_mode = *static_cast<const std::string_view*>(context);
            return test_mode == "slots-anchor" || test_mode == "slots-deferred" ? slot_floor : slot_alias;
        },
        [](const void* context, prefab_child_key key) noexcept -> std::optional<prefab_transform> {
            if (key.kind == "Record" && *static_cast<const std::string_view*>(context) == "slots-pose")
                return prefab_transform{{0, 0, 0}, slot_pose.yaw_radians, slot_pose.scale};
            return slot_pose;
        },
        [](const void* context, prefab_child_key) noexcept {
            return *static_cast<const std::string_view*>(context) == "slots-deferred";
        },
    };
    const khaoz::fp::FpScope scope;
    prefab_wire::texts strings;
    prefab_wire::dto_reading reading{scope, strings};
    const auto child = read_fixture_child(reading, row.source);
    return validate_prefab_slots(child, targets, slot_pose, "resource");
}

constexpr record_ref fixture_parent{"outside", {"world-floor", -46, 107}};

prefab_asset_remap_result remap_asset(const remap_case& row) {
    const auto parsed = read_prefab_asset({row.source, "asset"});
    const auto* file = std::get_if<std::unique_ptr<const payload_file<prefab_asset>>>(&parsed);
    REQUIRE(file != nullptr);
    const bindings table(row.keys);
    return remap_prefab_asset((*file)->data(), table.view(), fixture_parent);
}

prefab_remap_result remap(const remap_case& row) {
    if (row.mode == "split") {
        constexpr std::string_view resource_id = "stone";
        const auto resource = read_support_payload({row.source, resource_id});
        const auto* payload = std::get_if<std::unique_ptr<const payload_file<support_payload>>>(&resource);
        REQUIRE(payload != nullptr);
        return split_support_children("owner/北", resource_id, (*payload)->data());
    }
    const khaoz::fp::FpScope scope;
    prefab_wire::texts strings;
    prefab_wire::dto_reading reading{scope, strings};
    const auto child = read_fixture_child(reading, row.source);
    const bindings table(row.keys);
    return remap_prefab_child(child, table.view(),
                              row.mode == "missing-parent" ? std::nullopt : std::optional(fixture_parent));
}

std::string refusal_answer(const refusal& error) {
    const auto text = [&](refusal_field field, const refusal_text& detail) {
        return error.has(field) ? detail.view() : "-";
    };
    std::string result("refused~");
    result.append(std::to_string(static_cast<std::uint16_t>(error.reason)));
    const std::array details{
        text(refusal_field::field_path, error.field_path()),
        text(refusal_field::child_key_kind, error.child_key_kind()),
        text(refusal_field::child_key, error.child_key()),
        text(refusal_field::child_kind, error.child_kind()),
        text(refusal_field::entity_id, error.entity_id()),
        text(refusal_field::reference_path, error.reference_path()),
        text(refusal_field::record_id, error.record_id()),
        text(refusal_field::world_id, error.world_id()),
        text(refusal_field::subject_kind, error.subject_kind()),
    };
    for (const auto detail : details)
        result.append("~").append(detail);
    const auto append_key = [&](refusal_field field, const refusal_key& patch) {
        result.append("~");
        if (error.has(field))
            result.append(patch.surface_id.view())
                .append(",")
                .append(std::to_string(patch.slot_x))
                .append(",")
                .append(std::to_string(patch.slot_z));
        else
            result.append("-");
    };
    append_key(refusal_field::patch, error.patch());
    result.append("~").append(text(refusal_field::expected_child_kind, error.expected_child_kind()));
    std::string_view scope = "-";
    if (error.has(refusal_field::reference_scope))
        scope = error.reference_scope() == 0 ? "Local" : "World";
    result.append("~").append(scope);
    append_key(refusal_field::actual_anchor, error.actual_anchor());
    result.append("~").append(text(refusal_field::resource_id, error.resource_id()));
    return result;
}

std::string child_rows(std::span<const prefab_child> children) {
    const khaoz::fp::FpScope scope;
    std::string result;
    for (const auto& child : children) {
        if (!result.empty())
            result += '|';
        std::string json;
        form_writer writer(scope, json, member_order::written);
        prefab_wire::converter<prefab_child>::write(writer, child);
        result += hex(json);
    }
    return result;
}

std::string asset_rows(const remap_case& row) {
    const auto mapped = remap_asset(row);
    if (const auto* error = std::get_if<refusal>(&mapped))
        return refusal_answer(*error);
    const auto& asset = std::get<std::unique_ptr<const prefab_asset_product>>(mapped)->data();
    auto result = child_rows(asset.children);
    const auto annotation = [&](std::string_view label, prefab_reference reference) {
        result.append("|")
            .append(label)
            .append("~")
            .append(reference.scope)
            .append("~")
            .append(reference.kind)
            .append("~")
            .append(reference.id);
    };
    for (const auto roof : asset.roofs)
        annotation("roof", roof);
    for (const auto& attachment : asset.materialized_attachments) {
        annotation("attachment", attachment.placement);
        result.append("~").append(attachment.resource_id).append("~").append(attachment.resource_sha256);
        for (const auto& child : attachment.children) {
            annotation("capture", child.child);
            result.append("~").append(child.source_digest);
        }
    }
    return result;
}

std::string answer(const remap_case& row) {
    if (row.mode.starts_with("slots-")) {
        const auto error = check_slots(row);
        return error ? refusal_answer(*error) : "ok";
    }
    if (row.mode.starts_with("asset"))
        return asset_rows(row);
    const auto mapped = remap(row);
    if (const auto* error = std::get_if<refusal>(&mapped))
        return refusal_answer(*error);
    return child_rows(std::get<std::unique_ptr<const prefab_child_product>>(mapped)->children());
}

void compare(std::string_view group) {
    std::ifstream fixture("fixtures/map/prefab-remap.tsv");
    REQUIRE(fixture.is_open());
    std::size_t rows = 0;
    for (std::string line; std::getline(fixture, line);) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto cols = fields(line, '\t');
        REQUIRE(cols.size() == 6);
        if (cols[0] != group)
            continue;
        CAPTURE(cols[1]);
        const auto actual = answer({cols[2], cols[3], cols[4]});
        if (actual != cols[5]) {
            const auto first = std::ranges::mismatch(actual, cols[5]);
            const auto offset = static_cast<std::size_t>(first.in1 - actual.begin());
            CAPTURE(offset);
            CAPTURE(actual.substr(offset, 100));
            CAPTURE(cols[5].substr(offset, 100));
            FAIL_CHECK("remap differs from the managed trace");
        }
        ++rows;
    }
    CHECK(rows > 0);
}

} // namespace

TEST_CASE("world bindings, parent replacement and support child bytes match the managed reader" *
          doctest::test_suite("map_prefab_remap")) {
    compare("directed");
}

TEST_CASE("seeded shuffled topology remaps match the managed reader" * doctest::test_suite("map_prefab_remap_seeds")) {
    compare("seeds");
}
