#pragma once

#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/store/version.hpp"

#include <algorithm>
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

/// Publishes every world before the first query, so an earlier one answers as a retained read.
inline void replay_worlds(const tile_command& step, row_reader input, const world_format& format, row_sink& sink) {
    test::product_document document;
    std::vector<std::shared_ptr<const version>> worlds(input.count(format.world_bytes));
    for (auto& world : worlds)
        world = document.publish(format.read_world(input)).snapshot;
    manifest_frame rows;
    for (const auto& world : worlds)
        for (row_reader queries(input.remaining()); !queries.remaining().empty();)
            format.answer(step.scope, *world, queries, rows);
    sink.append(step, rows.encode(step.input.step));
}

inline constexpr std::size_t ground_world_bytes = 16;

template <class T> std::optional<std::vector<T>> read_ground_layer(row_reader& input) {
    const auto length = integer(input);
    if (length < 0)
        return std::nullopt;
    std::vector<T> values(static_cast<std::size_t>(length), static_cast<T>(input.word()));
    for (auto edits = input.count(8); edits > 0; --edits) {
        const auto index = input.word();
        values.at(index) = static_cast<T>(input.word());
    }
    return values;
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

/// A key is one UTF-16 unit, 0 for empty text or -1 for null.
inline nullable_manifest_text read_key(row_reader& input) {
    const auto key = integer(input);
    if (key < 0)
        return std::nullopt;
    if (key == 0)
        return std::string{};
    if (key < 0x80)
        return std::string(1, static_cast<char>(key));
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
