#pragma once

#include "tiles_trace_rows.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/catalog_schema.hpp"

#include <bit>
#include <charconv>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <string>
#include <string_view>
#include <system_error>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {

inline std::string unhex(std::string_view hex) {
    REQUIRE(hex.size() % 2 == 0);
    std::string bytes;
    for (std::size_t i = 0; i < hex.size(); i += 2) {
        unsigned byte{};
        const auto* start = hex.data() + i;
        const auto [end, error] = std::from_chars(start, start + 2, byte, 16);
        REQUIRE(error == std::errc{});
        REQUIRE(end == start + 2);
        bytes.push_back(static_cast<char>(byte));
    }
    return bytes;
}

template <typename Integer> void write_little(std::string& bytes, Integer value) {
    const auto bits = static_cast<std::uint64_t>(value);
    for (unsigned shift = 0; shift < sizeof(value) * 8; shift += 8)
        bytes.push_back(static_cast<char>((bits >> shift) & 0xffU));
}

class manifest_frame {
  public:
    void text(std::uint32_t id, std::optional<std::string_view> value) {
        field(id, field_type::utf8, value.value_or(""), value.has_value());
    }

    /// Literal UTF-16LE bytes.
    void units(std::uint32_t id, std::optional<std::string_view> value) {
        field(id, field_type::raw_utf16le, value.value_or(""), value.has_value());
    }

    void digest(std::uint32_t id, std::string_view hex) { field(id, field_type::sha256, unhex(hex), true); }

    template <typename Number> void number(std::uint32_t id, field_type type, std::optional<Number> value) {
        std::string data;
        if (value) {
            if constexpr (sizeof(Number) == 8)
                write_little(data, std::bit_cast<std::uint64_t>(*value));
            else if constexpr (sizeof(Number) == 4)
                write_little(data, std::bit_cast<std::uint32_t>(*value));
            else if constexpr (sizeof(Number) == 2)
                write_little(data, std::bit_cast<std::uint16_t>(*value));
            else
                write_little(data, std::bit_cast<std::uint8_t>(*value));
        }
        field(id, type, data, value.has_value());
    }

    template <typename List> void count(std::uint32_t id, const std::optional<List>& list) {
        const auto value = list ? std::optional(static_cast<std::uint32_t>(list->size())) : std::nullopt;
        number(id, field_type::u32, value);
    }

    void signed_word(std::uint32_t id, std::optional<std::int32_t> value) { number(id, field_type::i32, value); }

    void present_row(std::uint32_t id, bool present) {
        number(id, field_type::boolean, std::optional(static_cast<std::uint8_t>(present)));
    }

    std::string encode(std::uint32_t step) const {
        std::string bytes;
        write_little(bytes, step);
        write_little(bytes, count_);
        return bytes + fields_;
    }

    void append(const manifest_frame& frame) {
        count_ += frame.count_;
        fields_ += frame.fields_;
    }

  private:
    void field(std::uint32_t id, field_type type, std::string_view data, bool present) {
        write_little(fields_, id);
        fields_.push_back(static_cast<char>(type));
        fields_.push_back(present ? '\1' : '\0');
        write_little(fields_, static_cast<std::uint32_t>(data.size()));
        fields_.append(data);
        ++count_;
    }

    std::uint32_t count_ = 0;
    std::string fields_;
};

enum class catalog_phase : std::uint8_t { constraints, typed };

template <class Replay> void replay_catalog_steps(catalog_phase phase, Replay replay) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        std::uint32_t next = phase == catalog_phase::typed ? 6201U : 6001U;
        get(root, "common").for_each_element([&](std::size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "7")
                return;
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            std::string_view native;
            sides.for_each_element([&](std::size_t index, json::node side) {
                if (index == 0)
                    REQUIRE(side.string() == "managed");
                else
                    native = side.string();
            });
            REQUIRE((native == "native-schema" || native == "native-catalog"));
            if ((phase == catalog_phase::typed) != (native == "native-catalog"))
                return;
            const auto step = next++;
            CAPTURE(step);
            REQUIRE(get(entry, "step").number_text() == std::to_string(step));
            replay(scope, step, unhex(get(entry, "input").string()), unhex(get(entry, "expected").string()));
        });
        CHECK(next == (phase == catalog_phase::typed ? 6256U : 6128U));
    }));
}

inline std::string schema_frame(std::uint32_t step, const schema_report& report, khaoz_status status) {
    manifest_frame rows;
    const auto& refusal = report.refusal;
    rows.number(101, field_type::u32, std::optional(status));
    rows.number(102, field_type::u32,
                refusal.reason ? std::optional(static_cast<std::uint32_t>(*refusal.reason)) : std::nullopt);
    rows.text(103, refusal.source_name);
    rows.text(104, refusal.field);
    if (refusal.untyped != refusal_detail::untyped_failure::none)
        rows.number(111, field_type::u8, std::optional(static_cast<std::uint8_t>(refusal.untyped)));
    rows.number(112, field_type::u8, std::optional(static_cast<std::uint8_t>(refusal.cause)));
    const auto count = [&](std::uint32_t id, std::size_t size) {
        const bool mismatch = refusal.reason == KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH;
        rows.number(id, field_type::u32, mismatch ? std::optional(static_cast<std::uint32_t>(size)) : std::nullopt);
    };
    count(170, report.fields.size());
    for (const auto& path : report.fields)
        rows.text(171, path);
    count(172, report.findings.size());
    for (const auto& finding : report.findings) {
        rows.text(173, finding.instance_location);
        rows.text(174, finding.keyword);
        rows.text(175, finding.property_name);
    }
    return rows.encode(step);
}

inline void add_refusal(manifest_frame& rows, khaoz_status status, const refusal_detail& detail) {
    rows.number(101, field_type::u32, std::optional(status));
    const auto reason = detail.reason ? std::optional(static_cast<std::uint32_t>(*detail.reason)) : std::nullopt;
    rows.number(102, field_type::u32, reason);
    rows.text(103, detail.source_name);
    rows.text(104, detail.field);
    rows.signed_word(105, detail.format_version);
    rows.signed_word(106, detail.supported_format_version);
    rows.signed_word(107, detail.plane_count);
    rows.number(108, field_type::f32, detail.tile_size);
    rows.signed_word(109, std::nullopt);
    rows.signed_word(110, std::nullopt);
    const auto untyped = static_cast<std::uint8_t>(detail.untyped);
    rows.number(111, field_type::u8, untyped != 0 ? std::optional(untyped) : std::nullopt);
}

} // namespace khaoz::worlddata::tiles::trace
