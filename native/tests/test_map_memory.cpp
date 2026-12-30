#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_page_rich.hpp"
#include "map_patch_trace.hpp"
#include "map_test_folder.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/surface_storage_index.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <array>
#include <cstddef>
#include <fstream>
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

struct heap_bound {
    std::size_t multiplier;
    std::size_t fixed_bytes;

    [[nodiscard]] constexpr std::size_t for_input(std::size_t bytes) const noexcept {
        return multiplier * bytes + fixed_bytes;
    }
};

static_assert(sizeof(json::node) <= 16);
static_assert(sizeof(local_patch_issue) <= 24);
static_assert(sizeof(std::string) <= 32);
static_assert(sizeof(surface_index_entry) <= 256);

// Parsing: 20N for yyjson growth, 22N for retained text marks and 3N for the input copy.
constexpr std::size_t json_heap = 20 + 22 + 3;
constexpr std::size_t heap_fixed_bytes = 16'384;
// Patch: arena, record IDs, findings, Base64 and diagnostic strings.
constexpr heap_bound patch_bound{json_heap + 128 + 3 + 32 + 3 + 5, heap_fixed_bytes};
// Page: child vectors, duplicate-name nodes and path growth exceed the later 40N for typed rows and their checks.
constexpr heap_bound page_bound{json_heap + 24 + 16 + 3, heap_fixed_bytes};
// A flat array reserves its node list once and allocates no member-name set.
constexpr heap_bound flat_array_bound{24, 4096};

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
    auto zero_pairs = one_record_patch(R"({"type":"seam","id":"s","first":)" + side + R"(,"second":)" + side +
                                       R"(,"pairs":[)" + zeros + "]}");
    auto pretty_pairs = zero_pairs;
    pretty_pairs.insert(1, 2, ' ');
    return {
        {"zero-pairs", std::move(zero_pairs)},
        {"pretty-zero-pairs", std::move(pretty_pairs)},
        {"dense-text-faults", one_record_patch(joined(260'000, [](std::size_t) { return std::string("\"\xff\""); }))},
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
        {"pretty-child-growth", "[  " + joined(262'145, [](std::size_t) { return std::string("0"); }) + ']'},
        {"dense-text-faults", '[' + joined(260'000, [](std::size_t) { return std::string("\"\xff\""); }) + ']'},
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
    bool released = true;
    fail_each_allocation([] {},
                         [&] {
                             const auto live = test::live_allocations();
                             const bool reported = read();
                             released &= test::live_allocations() == live;
                             return reported;
                         });
    CHECK(released);
}

bool file_refused_for_memory(const surface_file_read& result) {
    const auto* failure = std::get_if<surface_storage_failure>(&result);
    return failure != nullptr && failure->detail && out_of_memory(*failure->detail);
}

/// The most bytes this thread held at one time since the watch started.
class byte_watch {
  public:
    byte_watch() noexcept : start_(test::live_bytes()) { test::reset_peak_bytes(); }
    [[nodiscard]] std::size_t peak() const noexcept { return static_cast<std::size_t>(test::peak_bytes() - start_); }

  private:
    std::ptrdiff_t start_;
};

/// Counts arena blocks too: libstdc++'s default resource asks for them with an alignment, which nobody counts.
class counted_memory final : public std::pmr::memory_resource {
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): std::pmr::memory_resource sets this order.
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (alignment > __STDCPP_DEFAULT_NEW_ALIGNMENT__)
            throw std::bad_alloc();
        return ::operator new(bytes);
    }
    void do_deallocate(void* memory, std::size_t, std::size_t) override { ::operator delete(memory); }
    [[nodiscard]] bool do_is_equal(const memory_resource& other) const noexcept override { return this == &other; }
};

patch_result decode_counted(std::string_view bytes) {
    static counted_memory memory;
    return decode_surface_patch(bytes, ground, memory);
}

bool decode_patch_out_of_memory(std::string_view bytes) {
    const auto result = decode_counted(bytes);
    const auto* error = std::get_if<patch_error>(&result);
    return error != nullptr && out_of_memory(error->first);
}

} // namespace

TEST_SUITE("map_memory") {

    TEST_CASE("a patch decode stays within its bound") {
        for (const auto& heavy : heavy_patches()) {
            CAPTURE(heavy.name);
            REQUIRE(heavy.bytes.size() <= 1'048'576);
            const byte_watch watch;
            const auto result = decode_counted(heavy.bytes);
            const auto peak = watch.peak();
            const auto* error = std::get_if<patch_error>(&result);
            CHECK((error == nullptr || !out_of_memory(error->first)));
            CHECK(peak <= patch_bound.for_input(heavy.bytes.size()));
        }
    }

    TEST_CASE("a page decode stays within its bound") {
        const auto digest = std::string(64, '0');
        for (const auto& heavy : heavy_pages()) {
            CAPTURE(heavy.name);
            REQUIRE(heavy.bytes.size() <= max_surface_page_bytes);
            const byte_watch watch;
            const auto result = decode_surface_index(heavy.bytes, {{0, 0, 1, 1}, digest, 1}, "s");
            const auto peak = watch.peak();
            CHECK_FALSE(refused_for_memory(result));
            CHECK(peak <= page_bound.for_input(heavy.bytes.size()));
            if (heavy.name == "pretty-child-growth")
                CHECK(peak <= flat_array_bound.for_input(heavy.bytes.size()));
        }
    }

    TEST_CASE("a patch read survives every failed allocation") {
        std::vector<std::string> payloads;
        for (std::uint32_t seed = 1; seed <= 20; ++seed)
            payloads.push_back(map_patch_tests::rich(seed));
        for (const auto& bytes : payloads) {
            survives_each_failure([&] { return decode_patch_out_of_memory(bytes); });
            const auto decoded = decode_counted(bytes);
            const auto* patch = std::get_if<surface_patch>(&decoded);
            REQUIRE(patch != nullptr);
            survives_each_failure([&] { return refused_for_memory(encode_surface_patch(*patch)); });
            survives_each_failure([&] { return refused_for_memory(surface_patch_digest(*patch)); });
            for (const auto& record : patch->data().records)
                survives_each_failure([&] { return refused_for_memory(surface_record_digest(ground, record)); });
        }
        const auto oversized = decode_counted(one_record_patch(space('"' + std::string(600'000, '+') + '"')));
        REQUIRE(std::holds_alternative<surface_patch>(oversized));
        const auto& oversized_patch = std::get<surface_patch>(oversized);
        survives_each_failure([&] { return refused_for_memory(encode_surface_patch(oversized_patch)); });
        // A cell rotation of 5 is a local finding, the other path out of the reader.
        auto found = one_record_patch({});
        found.replace(found.find("AAAAAAAAAAA="), 12, "AAAAAAAFAAA=");
        survives_each_failure([&] { return decode_patch_out_of_memory(found); });
        const auto damaged = one_record_patch(R"({"type":"\ud800","id":"r"})");
        REQUIRE(std::holds_alternative<patch_error>(decode_counted(damaged)));
        survives_each_failure([&] { return decode_patch_out_of_memory(damaged); });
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
        constexpr std::string_view damaged =
            R"({"surfaceId":"\ud800","covers":{"minX":0,"minZ":0,"maxXExclusive":1,"maxZExclusive":1},"pages":[]})";
        const directory_page_ref expected{"s", {0, 0, 1, 1}, std::string(64, '0')};
        REQUIRE(std::holds_alternative<refusal>(decode_surface_directory(damaged, expected)));
        survives_each_failure([&] { return refused_for_memory(decode_surface_directory(damaged, expected)); });
    }

    TEST_CASE("a file read, an index and a lookup survive every failed allocation") {
        const std::string contents(1'000, 'x');
        const auto bytes = std::as_bytes(std::span(contents));
        const auto digest = tiles::digest_hex(sha256(bytes));
        const std::array files{surface_memory_file{surface_file_kind::index, digest, bytes, {}}};
        const surface_memory_source source(files);
        survives_each_failure([&] { return file_refused_for_memory(source.read(surface_file_kind::index, digest)); });

        const map_trace::scratch_folder temp;
        const auto box = temp.path / "tiles" / "surfaces" / "i";
        std::filesystem::create_directories(box);
        std::ofstream(box / (digest + ".json"), std::ios::binary) << contents;
        const auto root_utf8 = temp.path.u8string();
        const std::string root(root_utf8.begin(), root_utf8.end());
        REQUIRE(std::holds_alternative<std::vector<std::byte>>(
            surface_folder_source(root).read(surface_file_kind::index, digest)));
        survives_each_failure([&] {
            const surface_folder_source folder(root);
            return file_refused_for_memory(folder.read(surface_file_kind::index, digest));
        });

        const std::array<std::string_view, 1> surfaces{"s"};
        const auto make = [&] {
            surface_index_entry entry{};
            entry.key = {"s", 0, 0};
            return surface_storage_index::make({{"s", {0, 0, 2, 2}, digest}, {"s", {2, 0, 4, 2}, digest}}, surfaces,
                                               {{digest, "s", {0, 0, 2, 2}, {{{0, 0, 2, 2}, digest, 1}}}},
                                               {{digest, "s", {0, 0, 2, 2}, {entry}}});
        };
        // The arguments are built before the failure is armed, since only the callee answers for memory.
        std::optional<std::vector<directory_page_ref>> manifest;
        std::optional<std::vector<resident_surface_directory>> directories;
        std::optional<std::vector<resident_surface_index>> indexes;
        const auto live_without_index = test::live_allocations();
        bool released = true;
        fail_each_allocation(
            [&] {
                surface_index_entry entry{};
                entry.key = {"s", 0, 0};
                manifest.emplace({directory_page_ref{"s", {0, 0, 2, 2}, digest}, {"s", {2, 0, 4, 2}, digest}});
                directories.emplace({resident_surface_directory{
                    digest, entry.key.surface_id, {0, 0, 2, 2}, {{{0, 0, 2, 2}, digest, 1}}}});
                indexes.emplace({resident_surface_index{digest, entry.key.surface_id, {0, 0, 2, 2}, {entry}}});
            },
            [&] {
                bool reported = false;
                {
                    const auto result = surface_storage_index::make(std::move(*manifest), surfaces,
                                                                    std::move(*directories), std::move(*indexes));
                    reported = refused_for_memory(result);
                }
                indexes.reset();
                directories.reset();
                manifest.reset();
                released &= test::live_allocations() == live_without_index;
                return reported;
            });
        CHECK(released);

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

    TEST_CASE("a patch that borrows its rows holds no block beside its owner") {
        const auto before = khaoz::test::live_bytes();
        const auto patch = patch_storage::retain_view({{"floor", 0, 0}, {0, 0, 1, 1}, {}, {}, {}, {}, {}, {}});
        CHECK(khaoz::test::live_bytes() - before == static_cast<std::ptrdiff_t>(sizeof(patch_storage)));
        CHECK(patch_storage::retained_bytes(patch) == sizeof(patch_storage));
    }

} // TEST_SUITE
