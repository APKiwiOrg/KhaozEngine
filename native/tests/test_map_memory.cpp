#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_page_rich.hpp"
#include "map_patch_trace.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/surface_storage_index.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <array>
#include <cstddef>
#include <memory_resource>
#include <new>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
namespace test = khaoz::test;
using test::fail_each_allocation;

// The most heap one decode takes, as a multiple of its input, for the inputs that make each reader take the most.
constexpr std::size_t patch_bound = 52;
constexpr std::size_t page_bound = 36;

constexpr patch_key_view ground{"ground", 0, 0};

struct input {
    std::string_view name;
    std::string bytes;
};

std::string one_record_patch(std::string_view records) {
    return std::string(R"({"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,)")
        .append(R"("width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=",)")
        .append(R"("presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[)")
        .append(records)
        .append("]}");
}

template <typename Item> std::string joined(std::size_t count, Item item) {
    std::string result;
    for (std::size_t i = 0; i < count; ++i) {
        if (i != 0)
            result += ',';
        result += item(i);
    }
    return result;
}

std::string space(std::string_view tags) {
    return std::string(R"({"type":"space","id":"s","kind":0,"parent":null,"aliasOf":null,"domainTags":[)")
        .append(tags)
        .append(R"(],"walls":[],"portals":[],"links":[]})");
}

std::vector<input> heavy_patches() {
    constexpr std::string_view key = R"({"surfaceId":"g","slotX":"0","slotZ":"0"})";
    const auto vertex = std::string(R"({"surfaceId":"g","address":{"x":"0","z":"0","d":1}})");
    const auto side = std::string(R"({"patch":)").append(key) + R"(,"from":)" + vertex + R"(,"to":)" + vertex + '}';
    const auto zeros = joined(520'000, [](std::size_t) { return std::string("0"); });
    return {
        {"zero-pairs", one_record_patch(R"({"type":"seam","id":"s","first":)" + side + R"(,"second":)" + side +
                                        R"(,"pairs":[)" + zeros + "]}")},
        {"many-tags",
         one_record_patch(space(joined(100'000, [](std::size_t i) { return '"' + std::to_string(i) + '"'; })))},
        {"many-openings", one_record_patch(joined(9'000,
                                                  [&](std::size_t i) {
                                                      return R"({"type":"opening","id":")" + std::to_string(i) +
                                                             R"(","patch":)" + std::string(key) +
                                                             R"(,"slotCells":[0]})";
                                                  }))},
        {"bad-names", one_record_patch(R"({"type":"opening","id":"r",)" +
                                       joined(90'000, [](std::size_t) { return std::string(R"("\ud800":0)"); }) + '}')},
        {"bad-values",
         one_record_patch('[' + joined(110'000, [](std::size_t) { return std::string(R"("\ud800")"); }) + ']')},
    };
}

std::string name(std::size_t i) {
    constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    return {alphabet[i >> 12U], alphabet[(i >> 6U) & 63U], alphabet[i & 63U]};
}

std::vector<input> heavy_pages() {
    const auto digest = std::string(64, '0');
    const auto ids = joined(43'000, [](std::size_t i) { return '"' + name(i) + '"'; });
    return {
        {"zeros", '[' + joined(524'000, [](std::size_t) { return std::string("0"); }) + ']'},
        {"empty-arrays", '[' + joined(349'000, [](std::size_t) { return std::string("[]"); }) + ']'},
        {"names", '{' + joined(131'000, [](std::size_t i) { return '"' + name(i) + "\":0"; }) + '}'},
        {"full-entry",
         R"({"surfaceId":"s","covers":{"minX":0,"minZ":0,"maxXExclusive":1,"maxZExclusive":1},"entries":[{"key":)"
         R"({"surfaceId":"s","slotX":"0","slotZ":"0"},"cells":{"minX":0,"minZ":0,"maxXExclusive":1,)"
         R"("maxZExclusive":1},"minHeightUnits":0,"maxHeightUnits":0,"payloadSha256":")" +
             digest + R"(","semanticSha256":")" + digest + R"(","dependencies":[],"recordIds":[)" + ids +
             R"(],"incidentRecords":[],"spaceIds":[]}]})"},
    };
}

bool out_of_memory(const refusal& value) { return value.reason == refusal_reason::out_of_memory; }

template <typename Result> bool refused_for_memory(const Result& result) {
    const auto* error = std::get_if<refusal>(&result);
    return error != nullptr && out_of_memory(*error);
}

/// Every allocation of the read fails once. Each failure is reported as such and leaves nothing behind.
template <typename Read> void survives_each_failure(Read read) {
    fail_each_allocation([] {},
                         [&] {
                             const auto live = test::live_allocations();
                             const bool reported = read();
                             const auto left = test::live_allocations();
                             CHECK(left == live);
                             return reported;
                         });
}

bool decode_patch_out_of_memory(std::string_view bytes) {
    const auto result = decode_surface_patch(bytes, ground);
    const auto* error = std::get_if<patch_error>(&result);
    return error != nullptr && out_of_memory(error->first);
}

} // namespace

TEST_SUITE("map_memory") {

    TEST_CASE("a patch decode stays within its bound") {
        for (const auto& heavy : heavy_patches()) {
            CAPTURE(heavy.name);
            REQUIRE(heavy.bytes.size() <= 1'048'576);
            const test::byte_watch watch;
            const auto result = decode_surface_patch(heavy.bytes, ground);
            const auto peak = watch.peak();
                        const auto* error = std::get_if<patch_error>(&result);
                        CHECK((error == nullptr || !out_of_memory(error->first)));
                        CHECK(peak <= patch_bound * heavy.bytes.size());
        }
    }

    TEST_CASE("a page decode stays within its bound") {
        const auto digest = std::string(64, '0');
        for (const auto& heavy : heavy_pages()) {
            CAPTURE(heavy.name);
            REQUIRE(heavy.bytes.size() <= max_surface_page_bytes);
            const test::byte_watch watch;
            const auto result = decode_surface_index(heavy.bytes, {{0, 0, 1, 1}, digest, 1}, "s");
            const auto peak = watch.peak();
                        CHECK_FALSE(refused_for_memory(result));
                        CHECK(peak <= page_bound * heavy.bytes.size());
        }
    }

    TEST_CASE("a patch read survives every failed allocation") {
        std::vector<std::string> payloads;
        for (std::uint32_t seed = 1; seed <= 20; ++seed)
            payloads.push_back(map_patch_tests::rich(seed));
        for (const auto& bytes : payloads) {
            survives_each_failure([&] { return decode_patch_out_of_memory(bytes); });
            const auto decoded = decode_surface_patch(bytes, ground);
            const auto* patch = std::get_if<surface_patch>(&decoded);
            REQUIRE(patch != nullptr);
            survives_each_failure([&] { return refused_for_memory(encode_surface_patch(*patch)); });
            survives_each_failure([&] { return refused_for_memory(surface_patch_digest(*patch)); });
            for (const auto& record : patch->data().records)
                survives_each_failure([&] { return refused_for_memory(surface_record_digest(ground, record)); });
        }
        // A cell rotation of 5 is a local finding, the other path out of the reader.
        auto found = one_record_patch({});
        found.replace(found.find("AAAAAAAAAAA="), 12, "AAAAAAAFAAA=");
        survives_each_failure([&] { return decode_patch_out_of_memory(found); });
    }

    TEST_CASE("a page read survives every failed allocation") {
        for (std::uint32_t seed = 1; seed <= 20; ++seed) {
            const auto directory = map_page_trace::rich_page(seed, true, false);
            const auto index = map_page_trace::rich_page(seed, false, false);
            const auto digest = std::string(64, '0');
            const directory_page_ref expected_directory{directory.surface, directory.covers, digest};
            const index_page_ref expected_index{index.covers, digest, index.entries};
            survives_each_failure(
                [&] { return refused_for_memory(decode_surface_directory(directory.bytes, expected_directory)); });
            survives_each_failure(
                [&] { return refused_for_memory(decode_surface_index(index.bytes, expected_index, index.surface)); });
        }
    }

    TEST_CASE("a file read, an index and a lookup survive every failed allocation") {
        const std::string contents(1'000, 'x');
        const auto bytes = std::as_bytes(std::span(contents));
        const auto digest = tiles::digest_hex(sha256(bytes));
        const std::array files{surface_memory_file{surface_file_kind::index, digest, bytes, {}}};
        const surface_memory_source source(files);
        survives_each_failure([&] {
            const auto result = source.read(surface_file_kind::index, digest);
            const auto* failure = std::get_if<surface_storage_failure>(&result);
            return failure != nullptr && failure->detail && out_of_memory(*failure->detail);
        });

        const std::array<std::string_view, 1> surfaces{"s"};
        const auto make = [&] {
            surface_index_entry entry{};
            entry.key = {"s", 0, 0};
            return surface_storage_index::make({{"s", {0, 0, 2, 2}, digest}, {"s", {2, 0, 4, 2}, digest}}, surfaces,
                                               {{digest, {{{0, 0, 2, 2}, digest, 1}}}}, {{digest, {entry}}});
        };
        // The arguments are built before the failure is armed, since only the callee answers for memory.
        std::optional<std::vector<directory_page_ref>> manifest;
        std::optional<std::vector<resident_surface_directory>> directories;
        std::optional<std::vector<resident_surface_index>> indexes;
        fail_each_allocation(
            [&] {
                surface_index_entry entry{};
                entry.key = {"s", 0, 0};
                manifest.emplace({directory_page_ref{"s", {0, 0, 2, 2}, digest}, {"s", {2, 0, 4, 2}, digest}});
                directories.emplace({resident_surface_directory{digest, {{{0, 0, 2, 2}, digest, 1}}}});
                indexes.emplace({resident_surface_index{digest, {entry}}});
            },
            [&] {
                const auto result = surface_storage_index::make(std::move(*manifest), surfaces, std::move(*directories),
                                                                std::move(*indexes));
                return refused_for_memory(result);
            });

        const auto made = make();
        const auto* index = std::get_if<surface_storage_index>(&made);
        REQUIRE(index != nullptr);
        survives_each_failure([&] {
            surface_page_budget budget(8);
            const auto problem =
                index->covering("s", {0, 0, 4, 2}, &budget, [](const auto&) { return std::optional<refusal>{}; });
            return problem && out_of_memory(*problem);
        });
    }

    TEST_CASE("the arena of a patch stops at 128 times its input") {
        patch_storage_budget budget(*std::pmr::new_delete_resource(), 100);
        constexpr std::size_t ceiling = 128 * 100 + 8192;
        void* whole = budget.allocate(ceiling, 8);
        CHECK_THROWS_AS(static_cast<void>(budget.allocate(1, 1)), std::bad_alloc);
        budget.deallocate(whole, ceiling, 8);
        void* again = budget.allocate(ceiling, 8);
        budget.deallocate(again, ceiling, 8);
        CHECK_THROWS_AS(static_cast<void>(budget.allocate(ceiling + 1, 8)), std::bad_alloc);
    }

} // TEST_SUITE
