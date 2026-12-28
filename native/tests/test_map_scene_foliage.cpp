#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_foliage_acquire.hpp"

#include <doctest/doctest.h>

#include <charconv>
#include <fstream>
#include <ostream>
#include <string>
#include <string_view>

namespace {
using namespace map_prefab_inventory_trace;

std::int64_t amount(std::string_view text) {
    std::int64_t value{};
    const auto result = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == text.data() + text.size());
    return value;
}

std::string chunk_text(foliage::coord key) { return std::to_string(key.x) + "/" + std::to_string(key.z); }

std::string names(std::span<const scene_dependency_key> keys) {
    std::string text;
    for (const auto key : keys)
        if (key.kind == "Foliage") {
            if (!text.empty())
                text.push_back(',');
            text.append(key.id);
        }
    return text;
}

std::string layers(const scene_foliage_result& result) {
    if (result.status != scene_status::ready)
        return "-";
    std::string text;
    for (const auto& layer : result.layers) {
        if (!text.empty())
            text.push_back(';');
        text.append(layer.description->id).push_back(':');
        for (std::size_t index = 0; index < layer.densities.size(); ++index) {
            const auto& density = layer.densities[index];
            if (index != 0)
                text.push_back(',');
            if (density.chunk)
                text.append(chunk_text(density.chunk->key)).append("=").append(hex_text(density.chunk->sha256));
            else
                FAIL("Expected an acquired density chunk");
        }
    }
    return text;
}

std::vector<scene_foliage_chunk_request> requests(std::string_view value) {
    std::vector<scene_foliage_chunk_request> pending;
    while (!value.empty()) {
        const auto end = value.find(',');
        const auto fields = columns<3>(value.substr(0, end), '/');
        const foliage::coord key{static_cast<std::int32_t>(amount(fields[1])),
                                 static_cast<std::int32_t>(amount(fields[2]))};
        pending.push_back({fields[0], key});
        if (end == std::string_view::npos)
            break;
        value.remove_prefix(end + 1);
    }
    return pending;
}

std::unique_ptr<open_map> opened(open_map_result result) {
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(result));
    return std::get<std::unique_ptr<open_map>>(std::move(result));
}

scene_demand_result demand_for(const open_map& map, scene_demand_limits limits = {},
                               std::span<const scene_dependency_key> owners = {}) {
    const auto lease = map.lease();
    const auto verified = verify_assets(source(*lease.picture().root, "shore"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    const auto generation = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(verified));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    scene_scope scope{};
    const std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    scope.surfaces.minimum = {40, 40};
    scope.surfaces.maximum = {41, 41};
    scope.surfaces.roles = roles;
    scope.draw = {40, -1, 40, 41, 1, 41};
    return discover_scene(map, std::get<std::shared_ptr<const scene_generation>>(generation), scope, limits,
                          scene_foliage_demand{owners, {}}, scene_merge_mode::defer);
}

} // namespace

TEST_CASE("foliage demands retain the same chunks and equivalent charges across native storage forms" *
          doctest::test_suite("map_scene_foliage")) {
    const auto whole = opened(open_map::from_file("fixtures/map/maps/shore/whole.json"));
    const auto stored = opened(open_map::from_folder("fixtures/map/maps/shore/tiled"));
    const auto resident = demand_for(*whole);
    const auto tiled = demand_for(*stored);
    REQUIRE(resident.status == scene_status::ready);
    REQUIRE(tiled.status == scene_status::ready);
    std::ifstream input("fixtures/map/scene-foliage.tsv");
    REQUIRE(input.good());
    std::string line;
    std::size_t tested = 0;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<12>(line, '\t');
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        const auto wanted = requests(row[2]);
        scene_demand_limits limits;
        if (row[1] == "pack-charge")
            limits.foliage = scene_foliage_limits{.source_bytes = 2099};
        const auto actual = acquire_scene_foliage(row[0] == "tiled" ? tiled : resident, limits,
                                                  std::span<const scene_foliage_chunk_request>(wanted));
        const auto status = row[3] == "CompleteForScope" ? scene_status::ready : scene_status::capacity_exceeded;
        CHECK(actual.status == status);
        CHECK(names(actual.required) == row[4]);
        CHECK(names(actual.present) == row[5]);
        if (actual.status == scene_status::ready)
            CHECK(names(actual.empty) == row[6]);
        CHECK(names(actual.unavailable) == row[7]);
        CHECK(layers(actual) == row[8]);
        CHECK(actual.source_bytes == static_cast<std::uint64_t>(amount(row[9])));
        if (row[10] != "-") {
            REQUIRE(actual.detail.has_value());
            CHECK(actual.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).budget().view() == row[10]);
            CHECK(actual.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).actual_count() ==
                  amount(row[11]));
        }
        if (row[0] == "whole" || row[1] == "pack-charge")
            CHECK(actual.file_reads == 0);
        else if (row[1] == "reverse")
            CHECK(actual.file_reads == 2);
        if (row[0] == "tiled" && row[1] == "pack-charge") {
            scene_demand_limits prepared{.prepared_bytes = 140};
            const auto discovery = demand_for(*stored, prepared);
            REQUIRE(discovery.status == scene_status::ready);
            CHECK_FALSE(discovery.merged.has_value());
            const auto refused =
                acquire_scene_foliage(discovery, prepared, std::span<const scene_foliage_chunk_request>(wanted));
            CHECK(refused.status == scene_status::capacity_exceeded);
            REQUIRE(refused.detail.has_value());
            CHECK(refused.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).budget().view() ==
                  "MaxPreparedBytes");
            CHECK(refused.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).actual_count() == 2240);
            CHECK(refused.file_reads == 0);
        }
        ++tested;
    }
    CHECK(tested > 0);
}

TEST_CASE("a missing advertised pack leaves its foliage chunk unavailable" * doctest::test_suite("map_scene_foliage")) {
    namespace fs = std::filesystem;
    map_trace::scratch_folder folder;
    fs::copy("fixtures/map/maps/shore/tiled", folder.path, fs::copy_options::recursive);
    const auto map = opened(open_map::from_folder(map_trace::text_of(folder.path)));
    const auto demand = demand_for(*map);
    REQUIRE(demand.status == scene_status::ready);
    const auto& source = *demand.backing->foliage_source();
    const auto* bank = source.find_layer("bank");
    REQUIRE(bank != nullptr);
    REQUIRE_FALSE(bank->chunks.empty());
    const auto key = bank->chunks.front().key;
    const auto location = source.lookup("bank", key);
    const auto located = location.value_or(foliage::density_location{});
    REQUIRE(located.stored != nullptr);
    const auto& pack = *located.stored;
    const auto filename = folder.path / "tiles" / "foliage" /
                          ("r_" + std::to_string(pack.region.x) + "_" + std::to_string(pack.region.z)) /
                          (std::string(pack.sha256) + ".pack");
    auto bytes = map_trace::bytes_of(filename);
    REQUIRE(fs::remove(filename));
    const std::array requested{scene_foliage_chunk_request{"bank", key}};
    const auto result = acquire_scene_foliage(demand, {}, std::span<const scene_foliage_chunk_request>(requested));
    CHECK(result.status == scene_status::incomplete);
    CHECK(names(result.unavailable) == "bank/" + chunk_text(key));
    CHECK(names(result.present) == "bank/1/0");
    CHECK(result.file_reads == 2);
    CHECK(result.payload_reads == 2);
    CHECK(result.layers.empty());

    std::uint64_t reads = 0;
    map_trace::write_bytes(filename, bytes.substr(0, foliage::pack_header_bytes));
    const auto short_pack = source.read("bank", key, reads);
    REQUIRE(short_pack.detail.has_value());
    CHECK(short_pack.status == foliage::density_read_status::invalid);
    CHECK(short_pack.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).field_path().view() ==
          "ByteLength");

    bytes.back() = bytes.back() == 'a' ? 'b' : 'a';
    map_trace::write_bytes(filename, bytes);
    const auto corrupted = source.read("bank", key, reads);
    REQUIRE(corrupted.detail.has_value());
    CHECK(corrupted.status == foliage::density_read_status::invalid);
    CHECK(corrupted.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).reason ==
          refusal_reason::digest_mismatch);

    fs::resize_file(filename, foliage::pack_max_bytes + 1);
    const auto large = source.read("bank", key, reads);
    REQUIRE(large.detail.has_value());
    CHECK(large.status == foliage::density_read_status::capacity_exceeded);
    CHECK(large.detail.value_or(refusal(refusal_reason::prefab_state_unreadable)).limit() ==
          static_cast<std::int64_t>(foliage::pack_max_bytes));
    CHECK(reads == 3);
}

TEST_CASE("unavailable density preserves later keys and capacity refusals" * doctest::test_suite("map_scene_foliage")) {
    namespace fs = std::filesystem;
    std::ifstream setup("fixtures/map/foliage-continuation-map.tsv");
    std::string line;
    REQUIRE(static_cast<bool>(std::getline(setup, line)));
    if (!line.empty() && line.back() == '\r')
        line.pop_back();
    const auto fixture = columns<4>(line, '\t');
    const std::string bank_file(fixture[0]);
    const std::string deck_file(fixture[1]);
    const auto bytes = unhex(fixture[2]);
    const std::string manifest(fixture[3]);
    std::ifstream input("fixtures/map/foliage-continuation.tsv");
    REQUIRE(input.good());
    const std::array wanted{scene_foliage_chunk_request{"bank", {0, 0}}, scene_foliage_chunk_request{"deck", {0, 0}}};
    constexpr std::array owners{scene_dependency_key{"Placement", "roof"}};
    const auto rows = [](std::span<const scene_dependency_key> keys) {
        std::string output;
        for (const auto key : keys) {
            if (!output.empty())
                output.push_back(',');
            output.append(key.kind).append(":").append(key.id);
        }
        return output;
    };
    std::size_t cases = 0;
    while (std::getline(input, line)) {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();
        const auto row = columns<11>(line, '\t');
        CAPTURE(row[0]);
        map_trace::scratch_folder work;
        fs::copy("fixtures/map/maps/shore/tiled", work.path, fs::copy_options::recursive);
        map_trace::write_bytes(work.path / "map.json", manifest);
        map_trace::write_bytes(work.path / deck_file, bytes);
        if (row[0] == "damaged-and-missing") {
            auto damaged = map_trace::bytes_of(work.path / bank_file);
            damaged.back() = damaged.back() == 'a' ? 'b' : 'a';
            map_trace::write_bytes(work.path / bank_file, damaged);
        } else {
            REQUIRE(fs::remove(work.path / bank_file));
        }
        REQUIRE(fs::remove(work.path / deck_file));
        const auto map = opened(open_map::from_folder(map_trace::text_of(work.path)));
        scene_demand_limits limits;
        limits.foliage = scene_foliage_limits{.source_bytes = amount(row[1])};
        const auto demand = demand_for(*map, limits, owners);
        REQUIRE(demand.status == scene_status::ready);
        const auto actual = acquire_scene_foliage(demand, limits, std::span<const scene_foliage_chunk_request>(wanted));
        const auto expected = row[2] == "Incomplete" ? scene_status::incomplete : scene_status::capacity_exceeded;
        CHECK(actual.status == expected);
        CHECK(rows(actual.required) == row[3]);
        CHECK(rows(actual.present) == row[4]);
        CHECK(rows(actual.unavailable) == row[5]);
        CHECK(actual.source_bytes == static_cast<std::uint64_t>(amount(row[6])));
        CHECK(demand.metadata_rows == static_cast<std::uint64_t>(amount(row[7])));
        CHECK(demand.payload_reads + actual.payload_reads == static_cast<std::uint64_t>(amount(row[8])));
        CHECK(actual.layers.empty());
        if (expected == scene_status::incomplete)
            CHECK(names(actual.empty) == "deck/1/0");
        if (row[9] != "-") {
            CHECK(actual.detail.has_value());
            if (actual.detail) {
                CHECK(actual.detail->budget().view() == row[9]);
                CHECK(actual.detail->actual_count() == amount(row[10]));
            }
        }
        ++cases;
    }
    CHECK(cases > 0);
}
