#include "common/fp_scope.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/prefab_child_codec.hpp"
#include "worlddata/map/prefab_walk.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <fstream>
#include <new>
#include <optional>
#include <ostream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

struct trace {
    std::string rows;
    bool exhausted = false;

    void separator() {
        if (!rows.empty())
            rows += '|';
    }

    void key(const std::optional<patch_key_view>& value) {
        if (!value) {
            rows += '-';
            return;
        }
        rows.append(value->surface_id)
            .append("~")
            .append(std::to_string(value->slot_x))
            .append("~")
            .append(std::to_string(value->slot_z));
    }

    static std::optional<refusal> occurrence(void* context, const prefab_occurrence& value) noexcept {
        auto& out = *static_cast<trace*>(context);
        try {
            const auto path = value.path.text();
            out.separator();
            out.rows.append(path.view())
                .append("~")
                .append(value.kind)
                .append("~")
                .append(value.id)
                .append("~")
                .append(std::to_string(static_cast<std::uint8_t>(value.role)))
                .append(value.space ? "~1~-~" : "~0~-~")
                .append(value.record ? value.record->id : "-")
                .append("~");
            out.key(value.patch);
            return std::nullopt;
        } catch (const std::bad_alloc&) {
            return refusal(refusal_reason::out_of_memory);
        } catch (const std::length_error&) {
            return refusal(refusal_reason::out_of_memory);
        }
    }

    static void annotation(void* context, const prefab_reference& value) noexcept {
        auto& out = *static_cast<trace*>(context);
        try {
            out.separator();
            out.rows.append("annotation~")
                .append(value.scope)
                .append("~")
                .append(value.kind)
                .append("~")
                .append(value.id);
        } catch (const std::bad_alloc&) {
            out.exhausted = true;
        } catch (const std::length_error&) {
            out.exhausted = true;
        }
    }
};

prefab_child read_child(prefab_wire::dto_reading& reading, const json_value& value) {
    prefab_wire::preflight(value);
    prefab_wire::converter<prefab_child>::require(value, "$");
    return prefab_wire::converter<prefab_child>::read(reading, value, "$");
}

std::optional<refusal> support(prefab_wire::dto_reading& reading, const json_value& root, trace& out) {
    std::vector<prefab_surface> surfaces;
    std::vector<surface_patch> patches;
    root.for_each_element([&](std::size_t, const json_value& item) {
        auto child = read_child(reading, item);
        auto& value = std::get<prefab_surface_child>(child.value);
        surfaces.push_back(std::move(value.surface));
        for (auto& patch : value.patches)
            patches.push_back(std::move(patch));
    });
    const record_ref space{"support-space", {"support-floor", -2, 3}};
    return walk_prefab_support(surfaces, patches, space, {&out, trace::occurrence});
}

enum class walk_input : std::uint8_t { child, resource };

std::string answer(std::string_view input, walk_input mode) {
    try {
        const khaoz::fp::FpScope scope;
        prefab_wire::texts strings;
        prefab_wire::dto_reading reading{scope, strings};
        const auto root = json_value::document(input);
        trace out;
        if (mode == walk_input::child) {
            const auto child = read_child(reading, root);
            if (const auto error = walk_prefab_child(child, {&out, trace::occurrence}))
                return map_root_trace::refusal_row(*error);
            walk_prefab_annotations(child, {&out, trace::annotation});
            REQUIRE_FALSE(out.exhausted);
        } else if (const auto error = support(reading, root, out)) {
            return map_root_trace::refusal_row(*error);
        }
        return out.rows;
    } catch (const refusal_error& failure) {
        return map_root_trace::refusal_row(failure.detail);
    }
}

void compare_trace(const char* filename) {
    std::ifstream file(filename);
    REQUIRE(file.good());
    std::string row;
    std::size_t cases = 0;
    while (std::getline(file, row)) {
        if (!row.empty() && row.back() == '\r')
            row.pop_back();
        const auto name_end = row.find('\t');
        const auto mode_end = row.find('\t', name_end + 1);
        const auto input_end = row.find('\t', mode_end + 1);
        REQUIRE(input_end != std::string::npos);
        const std::string_view line(row);
        const auto name = line.substr(0, name_end);
        const auto mode = line.substr(name_end + 1, mode_end - name_end - 1);
        const auto input = line.substr(mode_end + 1, input_end - mode_end - 1);
        const auto expected = line.substr(input_end + 1);
        CAPTURE(name);
        const auto kind = mode == "child" ? walk_input::child : walk_input::resource;
        CHECK(answer(input, kind) == (expected == "-" ? std::string_view{} : expected));
        ++cases;
    }
    CHECK(cases > 0);
}

} // namespace

TEST_CASE("typed child and support reference paths match managed walks" * doctest::test_suite("map_prefab_walk")) {
    compare_trace("fixtures/map/prefab-walk.tsv");
}

TEST_CASE("shuffled and edited reference paths match managed walks" * doctest::test_suite("map_prefab_walk_seeds")) {
    compare_trace("fixtures/map/prefab-walk-seeds.tsv");
}
