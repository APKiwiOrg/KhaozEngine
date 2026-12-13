#include "tiles_trace_rows.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/manifest.hpp"

#include <bit>
#include <charconv>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <system_error>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::trace;

std::string unhex(std::string_view hex) {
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

    template <typename Number> void number(std::uint32_t id, field_type type, std::optional<Number> value) {
        std::string data;
        if (value) {
            if constexpr (sizeof(Number) == 8)
                write_little(data, std::bit_cast<std::uint64_t>(*value));
            else if constexpr (sizeof(Number) == 4)
                write_little(data, std::bit_cast<std::uint32_t>(*value));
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

void add_header(manifest_frame& rows, const manifest& m) {
    rows.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(m.format_version)));
    rows.text(2, m.id);
    rows.text(3, m.display_name);
    rows.number(4, field_type::f32, std::optional(m.tile_size));
    rows.signed_word(5, m.plane_count);
    rows.number(6, field_type::f32, std::optional(m.plane_height));
    rows.number(7, field_type::i64, std::optional(m.next_object_id));
    rows.count(8, m.catalog_paths);
    rows.count(9, m.regions);
    rows.count(10, m.markers);
    if (m.catalog_paths)
        for (const auto& path : *m.catalog_paths)
            rows.text(11, path);
    if (m.regions)
        for (const auto& region : *m.regions) {
            rows.present_row(12, region.has_value());
            if (!region)
                continue;
            rows.signed_word(13, region->rx);
            rows.signed_word(14, region->rz);
            rows.text(15, region->hash);
        }
    if (m.markers)
        for (const auto& marker : *m.markers) {
            rows.present_row(16, marker.has_value());
            if (!marker)
                continue;
            rows.text(17, marker->name);
            rows.signed_word(18, marker->x);
            rows.signed_word(19, marker->z);
            rows.signed_word(20, marker->plane);
            rows.count(21, marker->tags);
            if (marker->tags)
                for (const auto& tag : *marker->tags)
                    rows.text(22, tag);
        }
}

void add_refusal(manifest_frame& rows, khaoz_status status, const refusal_detail& detail) {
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

void check_row(const khaoz::fp::FpScope& scope, std::uint32_t step, manifest_input input, std::string_view expected) {
    manifest decoded;
    refusal_detail detail;
    const auto status = parse_manifest_header(scope, input, decoded, detail);
    manifest_frame rows;
    if (status == KHAOZ_OK) {
        REQUIRE(decoded.source_name == input.source_name);
        add_header(rows, decoded);
        if (input.tag == manifest_input_tag::migrated_original) {
            rows.number(201, field_type::u8, std::optional(static_cast<std::uint8_t>(input.tag)));
            rows.text(202, input.utf8);
            rows.text(203, decoded.source_name);
        }
    } else {
        add_refusal(rows, status, detail);
    }
    row_reader reader(std::as_bytes(std::span(expected)));
    const auto want = read_frame(reader);
    reader.end();
    const auto bytes = rows.encode(step);
    const auto mismatch = first_difference(want, std::as_bytes(std::span(bytes)));
    if (mismatch) {
        const auto describe = [](const std::optional<field>& field) {
            return field ? std::to_string(field->id) + "/" + std::to_string(static_cast<unsigned>(field->type)) + "/" +
                               std::to_string(field->present) + "/" + field_bits(field->bytes)
                         : std::string("absent");
        };
        FAIL_CHECK("Manifest step ", step, " at ordinal ", mismatch->ordinal, " expected ",
                   describe(mismatch->expected), " got ", describe(mismatch->actual));
    }
}

TEST_CASE("ManifestHeaderMatchesFrozenOriginalAndMigratedRows" * doctest::test_suite("tiles_manifest")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto find = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        const auto pending = find(root, "pending");
        REQUIRE(pending.kind() == json::value_kind::array);
        std::uint32_t next = 2001;
        bool migrated = false;
        for (std::size_t i = 0; i < pending.size(); ++i) {
            const auto entry = pending.at(i);
            const auto text = find(entry, "nativeInput");
            if (text.kind() == json::value_kind::missing)
                continue;
            REQUIRE(text.kind() == json::value_kind::string);
            const auto sides = find(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            REQUIRE(sides.at(0).string() == "managed");
            REQUIRE(sides.at(1).string() == "native-header");
            const auto step_text = find(entry, "step").number_text();
            std::uint32_t step{};
            const auto result = std::from_chars(step_text.data(), step_text.data() + step_text.size(), step);
            REQUIRE(result.ec == std::errc{});
            const auto tag = step == 3001 ? manifest_input_tag::migrated_original : manifest_input_tag::original;
            if (tag == manifest_input_tag::original) {
                REQUIRE(step == next++);
            } else {
                REQUIRE_FALSE(migrated);
                migrated = true;
            }
            const auto expected = unhex(find(entry, "expected").string());
            check_row(scope, step, {tag, text.string(), "world.json"}, expected);
        }
        CHECK(next == 2024);
        CHECK(migrated);
    }));
}

TEST_CASE("ManifestFileReaderRefusesTrustedLiveInput" * doctest::test_suite("tiles_manifest")) {
    const khaoz::fp::FpScope scope;
    manifest decoded;
    refusal_detail detail;
    const auto input =
        manifest_input{manifest_input_tag::trusted_live, R"({"formatVersion":1,"id":"live"})", "world.json"};
    CHECK(parse_manifest_header(scope, input, decoded, detail) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK_FALSE(detail.reason.has_value());
    CHECK(decoded.source_name.empty());
}

} // namespace
