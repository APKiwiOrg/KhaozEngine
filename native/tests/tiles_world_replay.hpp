#pragma once

#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_packed_replay.hpp"
#include "tiles_patch_product_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/store/version.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

/// Reads one query and adds the rows of its answer.
using query_rows = void(const fp::FpScope&, const version&, row_reader&, manifest_frame&);

/// A payload of counted worlds, then the queries that each of them answers.
struct world_format {
    /// The least number of bytes one world takes.
    std::size_t world_bytes;
    test::product_input (*read_world)(row_reader&);
    query_rows* answer;
};

using handover_twins = std::array<std::shared_ptr<const version>, 2>;

/// Refuses a frozen world that needs a short layer, mismatched plane count or overlapping membership.
bool can_handover_trace_world(const tile_command& step, const test::product_input& input);
handover_twins prepare_trace_twins(const tile_command& step, const test::product_input& input, const version& patch);

/// Publishes every world before the first query, so an earlier one answers as a retained read.
inline void replay_worlds(const tile_command& step, row_reader input, const world_format& format, row_sink& sink) {
    test::legacy_product_document document;
    struct pair {
        std::shared_ptr<const version> patch;
        handover_twins handovers;
    };
    std::vector<pair> worlds(input.count(format.world_bytes));
    for (auto& world : worlds) {
        const auto authored = format.read_world(input);
        world.patch = document.publish(authored).snapshot;
        world.handovers = prepare_trace_twins(step, authored, *world.patch);
    }
    packed_answers rows(step);
    for (const auto& world : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty();)
            rows.add([&](manifest_frame& answer) {
                auto start = queries;
                manifest_frame previous;
                format.answer(step.scope, *world.patch, queries, previous);
                for (const auto& handed : world.handovers) {
                    if (!handed)
                        continue;
                    auto again = start;
                    manifest_frame actual;
                    format.answer(step.scope, *handed, again, actual);
                    CHECK(again.remaining().size() == queries.remaining().size());
                    CHECK(actual.encode(step.input.step) == previous.encode(step.input.step));
                }
                answer.append(previous);
            });
    sink.append(step, rows.finish());
}

inline constexpr std::size_t ground_world_bytes = 16;

template <class T> std::optional<layer<T>> read_ground_layer(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    std::vector<T> values(static_cast<std::size_t>(length), static_cast<T>(input.word()));
    for (auto edits = input.count(8); edits > 0; --edits) {
        const auto index = input.word();
        values.at(index) = static_cast<T>(input.word());
    }
    return layer<T>(values);
}

/// A world whose planes carry six layers each, as the Ground family encodes it.
inline test::product_input read_ground_world(row_reader& input) {
    auto world = test::empty_world(integer(input));
    world.header.plane_height = single(input);
    world.header.tile_size = single(input);
    for (auto left = input.count(12); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        auto& body = world.residents.emplace_back(test::empty_region({rx, rz}, input.count(24)));
        for (auto& plane : body.planes) {
            plane.heights = read_ground_layer<std::int16_t>(input);
            plane.underlay = read_ground_layer<std::uint16_t>(input);
            plane.overlay = read_ground_layer<std::uint16_t>(input);
            plane.overlay_shape = read_ground_layer<std::uint8_t>(input);
            plane.overlay_rotation = read_ground_layer<std::uint8_t>(input);
            plane.settings = read_ground_layer<std::uint8_t>(input);
        }
    }
    return world;
}

/// Counted materials as key, id and kind.
inline void read_materials(row_reader& input, catalog_data& catalog) {
    for (auto left = input.count(12); left > 0; --left) {
        auto& row = catalog.materials.emplace_back();
        row.key = static_cast<std::uint16_t>(input.word());
        row.id = static_cast<std::uint16_t>(input.word());
        row.kind = static_cast<material_kind>(integer(input));
        row.source_name = std::string("water");
    }
}

/// Counted regions that the world knows but has not loaded.
inline void read_unloaded(row_reader& input, manifest& header) {
    auto& unloaded = header.regions.emplace();
    for (auto left = input.count(8); left > 0; --left) {
        const auto rx = integer(input), rz = integer(input);
        unloaded.emplace_back(manifest_region{rx, rz, std::string("AbC")});
    }
}

/// A world of the cell steps, then its materials, then its unloaded regions.
inline test::product_input read_water_world(row_reader& input) {
    auto world = read_ground_world(input);
    read_materials(input, world.catalog.emplace());
    read_unloaded(input, world.header);
    return world;
}

/// UTF-8 for well-formed text and raw units for any other, as the managed writer sends them.
inline manifest_text as_sent(std::u16string_view units) {
    std::string bytes;
    for (std::size_t i = 0; i < units.size(); ++i) {
        std::uint32_t point = units[i];
        if (point >= 0xd800 && point < 0xe000) {
            const std::uint32_t low = i + 1 < units.size() ? std::uint32_t{units[++i]} : 0U;
            if (point >= 0xdc00 || low < 0xdc00 || low >= 0xe000)
                return std::u16string(units);
            point = 0x10000 + ((point - 0xd800) << 10U) + (low - 0xdc00);
        }
        unsigned trailing = 0;
        for (const std::uint32_t limit : {0x80U, 0x800U, 0x10000U})
            trailing += point >= limit ? 1U : 0U;
        constexpr std::array<std::uint32_t, 4> leads{0, 0xc0, 0xe0, 0xf0};
        bytes.push_back(static_cast<char>(leads.at(trailing) | (point >> (6U * trailing))));
        for (auto left = trailing; left-- > 0;)
            bytes.push_back(static_cast<char>(0x80U | ((point >> (6U * left)) & 0x3fU)));
    }
    return bytes;
}

/// A flag, then the counted units of a text that is there.
inline nullable_manifest_text read_optional_text(row_reader& input) {
    if (input.word() == 0)
        return std::nullopt;
    std::u16string units;
    for (auto left = input.count(4); left > 0; --left)
        units.push_back(static_cast<char16_t>(input.word()));
    return as_sent(units);
}

/// A key is one UTF-16 unit, a code point that takes two, 0 for empty text or -1 for null.
inline nullable_manifest_text read_key(row_reader& input) {
    const auto key = integer(input);
    if (key < 0)
        return std::nullopt;
    if (key == 0)
        return std::string{};
    if (key < 0x80)
        return std::string(1, static_cast<char>(key));
    if (key > 0xffff) {
        const auto pair = static_cast<std::uint32_t>(key) - 0x10000U;
        return as_sent(std::u16string{static_cast<char16_t>(0xd800U + (pair >> 10U)),
                                      static_cast<char16_t>(0xdc00U + (pair & 0x3ffU))});
    }
    return std::u16string(1, static_cast<char16_t>(key));
}

/// Counted units, or -1 for null. A text goes to the patch as raw units unless it is ASCII.
inline nullable_manifest_text read_text(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    std::u16string units;
    for (std::int32_t i = 0; i < length; ++i)
        units.push_back(static_cast<char16_t>(input.word()));
    if (std::ranges::any_of(units, [](char16_t unit) { return unit >= 0x80; }))
        return units;
    std::string text;
    for (const char16_t unit : units)
        text.push_back(static_cast<char>(unit));
    return text;
}

inline std::optional<manifest_text_rows> read_tags(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    manifest_text_rows tags;
    for (std::int32_t i = 0; i < length; ++i)
        tags.push_back(read_text(input));
    return tags;
}

inline std::string little_endian(std::u16string_view units) {
    std::string bytes;
    for (const char16_t unit : units)
        write_little(bytes, static_cast<std::uint16_t>(unit));
    return bytes;
}

} // namespace khaoz::worlddata::tiles::trace
