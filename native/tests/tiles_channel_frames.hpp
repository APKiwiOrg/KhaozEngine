#pragma once

#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/product_read.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <ios>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <type_traits>

#include <doctest/doctest.h>

/// A channel row hands its fields to a visitor in declared order, each with its id, type, name and value.
namespace khaoz::worlddata::tiles::trace {

/// A boolean field as its byte.
inline std::uint8_t flag(bool value) { return value ? 1 : 0; }

/// The UTF-16LE bytes of a text that a channel row names. An absent one is empty.
using channel_text = std::optional<std::string>;

/// Reads a text of a channel and checks its range.
inline channel_text text_of(std::span<const std::uint8_t> text, text_range range) {
    if (!range.present) {
        CHECK(range.offset_bytes == 0);
        CHECK(range.length_bytes == 0);
        return std::nullopt;
    }
    CHECK(range.offset_bytes % 2 == 0);
    CHECK(range.length_bytes % 2 == 0);
    REQUIRE(std::uint64_t{range.offset_bytes} + range.length_bytes <= text.size());
    const auto units = text.subspan(range.offset_bytes, range.length_bytes);
    return std::string(units.begin(), units.end());
}

/// Appends the bytes that the digest of a channel covers.
struct field_digest {
    std::string& bytes;

    template <class Value> void operator()(std::uint32_t, field_type, std::string_view, Value value) const {
        if constexpr (std::is_same_v<Value, float>)
            write_little(bytes, std::bit_cast<std::uint32_t>(value));
        else
            write_little(bytes, value);
    }
};

/// Adds the fields of a row that the frame shows in full.
struct field_frame {
    manifest_frame& rows;

    template <class Value>
    void operator()(std::uint32_t id, field_type type, std::string_view, const Value& value) const {
        if constexpr (std::is_same_v<Value, channel_text>)
            rows.units(id, value);
        else
            rows.number(id, type, std::optional(value));
    }
};

/// The folder that KETT_ROWS names, or an empty text.
inline std::string rows_folder() {
#if defined(_WIN32)
    // MSVC deprecates getenv (C4996), and _dupenv_s is its supported replacement.
    char* raw = nullptr;
    std::size_t size = 0;
    std::string folder;
    if (_dupenv_s(&raw, &size, "KETT_ROWS") == 0 && raw != nullptr)
        folder = raw;
    std::free(raw);
    return folder;
#else
    const char* raw = std::getenv("KETT_ROWS");
    return raw != nullptr ? raw : "";
#endif
}

/// Every row of one table in one step as tab-separated text, for compare-tile-rows.py. It writes nothing without
/// KETT_ROWS.
class text_table {
  public:
    text_table(std::uint32_t step, std::string_view name) {
        if (const auto folder = rows_folder(); !folder.empty())
            path_ = folder + '/' + std::to_string(step) + '-' + std::string(name) + ".native.tsv";
    }

    /// `row` takes the visitor of its fields.
    template <class Row> void add(Row row) {
        if (path_.empty())
            return;
        std::string names, values;
        row([&](std::uint32_t, field_type, std::string_view name, const auto& value) {
            const std::string_view gap = values.empty() ? "" : "\t";
            names.append(gap).append(name);
            values.append(gap).append(spelled(value));
        });
        if (!file_.is_open()) {
            file_.open(path_, std::ios::binary | std::ios::trunc);
            REQUIRE(file_.is_open());
            file_ << names << '\n';
        }
        file_ << values << '\n';
    }

  private:
    template <class Value> static std::string spelled(const Value& value) {
        if constexpr (std::is_same_v<Value, float>) {
            std::array<char, 11> text{};
            std::snprintf(text.data(), text.size(), "0x%08x",
                          static_cast<unsigned>(std::bit_cast<std::uint32_t>(value)));
            return text.data();
        } else if constexpr (std::is_same_v<Value, channel_text>) {
            return value ? quoted(*value) : "absent";
        } else {
            return std::to_string(value);
        }
    }

    /// Printable ASCII stands for itself, any other unit for its hexadecimal number.
    static std::string quoted(std::string_view bytes) {
        std::string text = "\"";
        for (std::size_t i = 0; i + 1 < bytes.size(); i += 2) {
            const unsigned unit =
                static_cast<unsigned char>(bytes[i]) | (unsigned{static_cast<unsigned char>(bytes[i + 1])} << 8U);
            if (unit >= ' ' && unit <= '~' && unit != '"' && unit != '\\') {
                text.push_back(static_cast<char>(unit));
                continue;
            }
            std::array<char, 7> escaped{};
            std::snprintf(escaped.data(), escaped.size(), "\\u%04x", unit);
            text += escaped.data();
        }
        return text + '"';
    }

    std::string path_;
    std::ofstream file_;
};

/// Adds rows to the frame and to the text table of their kind.
class answer_rows {
  public:
    answer_rows(manifest_frame& rows, std::uint32_t answer) : rows_(rows), answer_(answer) {}

    void count(std::uint32_t id, std::size_t rows) {
        rows_.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(rows)));
    }

    template <class Fields> void add(text_table& table, Fields fields) {
        fields(field_frame{rows_});
        table.add([&](const auto& visit) {
            visit(0, field_type::u32, "answer", answer_);
            fields(visit);
        });
    }

  private:
    manifest_frame& rows_;
    std::uint32_t answer_;
};

template <class Visit> void origin_fields(const tile_origin& origin, const Visit& visit) {
    visit(4, field_type::i32, "origin.x", origin.x);
    visit(5, field_type::i32, "origin.z", origin.z);
    visit(6, field_type::f32, "metres_per_tile", origin.metres_per_tile);
}

struct channel_query {
    std::uint32_t answer;
    region_coord region;
    std::int32_t plane;
};

/// The channel that `build` makes of one region. The read of it has to succeed.
template <class Channel, class Build>
std::shared_ptr<const Channel> built(const version& world, product_need need, const channel_query& query, Build build) {
    const auto view = product_view_of(world, need);
    product_outcome outcome;
    auto channel = build(view, world.generation(), query.region, query.plane, outcome);
    REQUIRE_FALSE(outcome.failed());
    REQUIRE((channel != nullptr));
    CHECK(channel->generation == world.generation());
    return channel;
}

} // namespace khaoz::worlddata::tiles::trace
