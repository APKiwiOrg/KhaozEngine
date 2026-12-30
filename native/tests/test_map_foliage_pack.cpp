#include "map_prefab_inventory_trace.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/foliage_pack_source.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;
using namespace khaoz::worlddata;

constexpr std::string_view magic = "KEFOLPK1";

void write_int(std::span<std::byte> bytes, std::int32_t number) {
    const auto bits = std::bit_cast<std::uint32_t>(number);
    for (unsigned index = 0; index < 4; ++index)
        bytes[index] = static_cast<std::byte>((bits >> (index * 8)) & 255U);
}

std::vector<std::byte> generated(int seed) {
    const int count = 2 + seed % 5;
    std::vector<std::byte> bytes(foliage::pack_header_bytes +
                                 static_cast<std::size_t>(count) * foliage::pack_row_bytes);
    std::ranges::copy(std::as_bytes(std::span(magic)), bytes.begin());
    write_int(std::span(bytes).subspan(8, 4), count);
    for (int index = 0; index < count; ++index) {
        const auto offset = foliage::pack_data_offset(static_cast<std::size_t>(index));
        auto value = std::span(bytes).subspan(offset, foliage::density_bytes);
        const auto x = (seed % 2 == 0 ? 32760 : seed % 11) + index % 3;
        const auto z = (seed % 3 == 0 ? 32760 : seed % 17) + index / 3;
        write_int(std::span(bytes).subspan(offset - 40, 4), x);
        write_int(std::span(bytes).subspan(offset - 36, 4), z);
        const auto start = static_cast<unsigned>(seed) * 37U + static_cast<unsigned>(index) * 19U;
        for (std::size_t byte = 0; byte < value.size(); ++byte) {
            const auto at = static_cast<unsigned>(byte);
            value[byte] = static_cast<std::byte>(((start + at * 3U) ^ (at >> 3U)) & 255U);
        }
        const auto digest = sha256(value);
        std::ranges::copy(digest, std::span(bytes).subspan(offset - 32, 32).begin());
    }
    return bytes;
}

void damage(std::vector<std::byte>& bytes, std::string_view kind) {
    const auto first = foliage::pack_header_bytes;
    const auto second = first + foliage::pack_row_bytes;
    const auto offset = foliage::pack_data_offset(0);
    if (kind == "short")
        bytes.resize(first - 1);
    else if (kind == "large")
        bytes.resize(foliage::pack_max_bytes + 1);
    else if (kind == "magic")
        bytes[0] ^= std::byte{1};
    else if (kind == "zero")
        write_int(std::span(bytes).subspan(8, 4), 0);
    else if (kind == "negative")
        write_int(std::span(bytes).subspan(8, 4), -1);
    else if (kind == "count")
        write_int(std::span(bytes).subspan(8, 4), 16385);
    else if (kind == "length")
        bytes.pop_back();
    else if (kind == "key-x")
        write_int(std::span(bytes).subspan(first, 4), -1);
    else if (kind == "key-z")
        write_int(std::span(bytes).subspan(first + 4, 4), 32768);
    else if (kind == "duplicate")
        std::ranges::copy(std::span(bytes).subspan(first, 8), std::span(bytes).subspan(second, 8).begin());
    else if (kind == "order") {
        write_int(std::span(bytes).subspan(second, 4), 0);
        write_int(std::span(bytes).subspan(second + 4, 4), 0);
    } else if (kind == "raw-hash")
        bytes[offset] ^= std::byte{1};
    else if (kind == "early-key") {
        write_int(std::span(bytes).subspan(first, 4), -1);
        bytes[offset] ^= std::byte{1};
    } else if (kind == "early-hash") {
        bytes[offset] ^= std::byte{1};
        write_int(std::span(bytes).subspan(second, 4), -1);
    }
}

struct pack_fixture {
    std::string_view form;
    std::string_view key;
};

std::vector<std::byte> bytes_for(pack_fixture input) {
    const auto key = input.key;
    if (input.form == "file") {
        const auto raw = file(std::filesystem::path("fixtures/map") / key);
        const auto bytes = std::as_bytes(std::span(raw));
        return {bytes.begin(), bytes.end()};
    }
    int seed = 0;
    const auto read = std::from_chars(key.data(), key.data() + key.size(), seed);
    REQUIRE(read.ec == std::errc{});
    REQUIRE(read.ptr == key.data() + key.size());
    return generated(seed);
}

std::string compare_pack(std::vector<std::byte> bytes) {
    const auto result = foliage::density_pack::decode(std::move(bytes));
    if (const auto* error = std::get_if<refusal>(&result))
        return map_root_trace::refusal_row(*error);
    const auto& pack = *std::get<std::shared_ptr<const foliage::density_pack>>(result);
    std::string text;
    for (std::size_t index = 0; index < pack.size(); ++index) {
        const auto entry = pack.at(index);
        REQUIRE(entry.has_value());
        const auto& row = filled(entry);
        const auto found = pack.find(row.key);
        REQUIRE(found.has_value());
        const auto& lookup = filled(found);
        CHECK(lookup.sha256 == row.sha256);
        CHECK(std::ranges::equal(lookup.values, row.values));
        if (index != 0)
            text.push_back(';');
        text.append(std::to_string(row.key.x))
            .append("/")
            .append(std::to_string(row.key.z))
            .append("/")
            .append(hex_text(row.sha256));
    }
    CHECK_FALSE(pack.at(pack.size()).has_value());
    CHECK_FALSE(pack.find({-1, -1}).has_value());
    return text;
}

void replay_foliage_packs(bool seeded) {
    std::ifstream source("fixtures/map/foliage-packs.tsv");
    REQUIRE(source.good());
    std::size_t cases = 0;
    std::string line;
    while (std::getline(source, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<4>(line, '\t');
        if ((row[0] == "seed") != seeded)
            continue;
        CAPTURE(row[1]);
        CAPTURE(row[2]);
        auto bytes = bytes_for({.form = row[0], .key = row[1]});
        damage(bytes, row[2]);
        CHECK(compare_pack(std::move(bytes)) == row[3]);
        ++cases;
    }
    CHECK(cases > 0);
}

} // namespace

TEST_CASE("the pack reader matches managed headers, rows and refusal identifiers" *
          doctest::test_suite("map_foliage_pack")) {
    replay_foliage_packs(false);
}

TEST_CASE("seeded density packs match managed data and first damages" * doctest::test_suite("map_foliage_pack_seeds")) {
    replay_foliage_packs(true);
}

TEST_CASE("a pinned foliage pack stays live through repeated density reads" * doctest::test_suite("map_foliage_pack")) {
    const auto stored = open_map::from_folder("fixtures/map/maps/shore/tiled");
    const auto resident = open_map::from_file("fixtures/map/maps/shore/whole.json");
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(stored));
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(resident));
    const auto pinned = [](const auto& map) {
        const auto& open = *std::get<std::unique_ptr<open_map>>(map);
        auto result = foliage::foliage_pack_source::open(std::make_shared<const map_lease>(open.lease()));
        REQUIRE(std::holds_alternative<std::shared_ptr<const foliage::foliage_pack_source>>(result));
        return std::get<std::shared_ptr<const foliage::foliage_pack_source>>(std::move(result));
    };
    const auto tiled = pinned(stored);
    const auto whole = pinned(resident);
    for (const std::string_view id : {"bank", "deck"}) {
        const auto* raster = tiled->find_layer(id);
        REQUIRE(raster != nullptr);
        REQUIRE_FALSE(raster->chunks.empty());
        for (const auto& row : raster->chunks) {
            std::uint64_t file_reads = 0;
            std::uint64_t resident_reads = 0;
            {
                const auto first = tiled->read(id, row.key, file_reads);
                const auto second = tiled->read(id, row.key, file_reads);
                const auto inline_read = whole->read(id, row.key, resident_reads);
                REQUIRE(first.chunk.has_value());
                REQUIRE(second.chunk.has_value());
                REQUIRE(inline_read.chunk.has_value());
                CHECK(first.backing == second.backing);
                const auto& packed = filled(first.chunk);
                const auto& resident_chunk = filled(inline_read.chunk);
                CHECK(packed.sha256 == resident_chunk.sha256);
                CHECK(std::ranges::equal(packed.values, resident_chunk.values));
                CHECK(file_reads == 1);
                CHECK(resident_reads == 0);
            }
            const auto after_release = tiled->read(id, row.key, file_reads);
            REQUIRE(after_release.status == foliage::density_read_status::found);
            CHECK(file_reads == 2);
        }
    }
}
