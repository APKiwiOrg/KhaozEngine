#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/normal_form.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <new>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

#if defined(__SANITIZE_ADDRESS__)
#define KHAOZ_TEST_ADDRESS_SANITIZER
#elif defined(__has_feature)
#if __has_feature(address_sanitizer)
#define KHAOZ_TEST_ADDRESS_SANITIZER
#endif
#endif
#ifdef KHAOZ_TEST_ADDRESS_SANITIZER
#if __has_include(<sanitizer/asan_interface.h>)
#include <sanitizer/asan_interface.h>
#else
// The sanitizer names this function.
// NOLINTNEXTLINE(bugprone-reserved-identifier)
extern "C" int __asan_address_is_poisoned(const volatile void* address);
#endif
#endif

// Clang's Linux standard library headers omit the sized overload unless the compiler uses it for delete expressions.
void operator delete(void* pointer, std::size_t size) noexcept;

namespace {

namespace test = khaoz::test;
using namespace khaoz::worlddata::map;

constexpr std::size_t most_allocations = 100'000;

// Fails every allocation of the read in turn. Each failure answers out of memory and leaves nothing behind.
void fail_each_allocation(std::string_view text, root_form form) {
    const auto read = [&] {
        const auto result = read_map_root(text, {form, {}});
        const auto* const error = std::get_if<refusal>(&result);
        return error != nullptr && error->reason == refusal_reason::out_of_memory;
    };
    // The first read pays for what stays for the life of the process.
    REQUIRE_FALSE(read());
    for (std::size_t allowed = 0;; ++allowed) {
        REQUIRE(allowed < most_allocations);
        CAPTURE(allowed);
        const auto live = test::live_allocations();
        test::fail_allocation_after(allowed);
        const bool reported = read();
        const bool failed = !test::allocation_failure_pending();
        test::cancel_allocation_failure();
        CHECK(test::live_allocations() == live);
        REQUIRE(reported == failed);
        if (!failed)
            return;
    }
}

constexpr std::string_view head = R"({"formatVersion":9,"id":"a map with a name too long to stay inside the string",)";

// The most that a read of valid UTF-8 holds beside the file, one term for each thing that grows with the file.
// A vector that grows holds three times its elements at worst. Other encodings of the file cost up to six times it.
struct memory_terms {
    std::size_t file_bytes = 0;
    std::size_t longest_token_bytes = 0;
    std::size_t field_path_bytes = 0;
    std::size_t names_of_largest_object = 0;
    std::size_t escaped_name_bytes = 0;
    std::size_t tiles = 0;
    std::size_t tile_hash_bytes = 0;
    std::size_t surfaces = 0;
    std::size_t domain_tags = 0;
    std::size_t assets = 0;
    std::size_t retained_text_bytes = 0;
    std::size_t patches = 0;
    std::size_t patch_bytes = 0;
    std::size_t pages = 0;
    // Members of the objects that a digest copies as they are, such as those of a feature of the game's own.
    std::size_t copied_members = 0;
    std::size_t copied_name_bytes = 0;
    std::size_t listed_containers = 0;
    // The names of one object that has a name outside of ASCII, which are all folded before they are sorted.
    std::size_t folded_name_bytes = 0;

    [[nodiscard]] std::size_t bound() const {
        constexpr std::size_t growth = 3;
        // The root and one surface can hash at the same time. A value and the next name can precede a flush.
        constexpr std::size_t hash_buffers = 2;
        constexpr std::size_t hash_piece = 65'536;
        constexpr std::size_t escaped_pair = std::size_t{2} * 6;
        constexpr std::size_t delimiters = 64 + 8;
        // The result and the table's member lists are bounded by the schema and the depth limit.
        constexpr std::size_t fixed = 65'536;
        // Folding can grow both names being compared, and pre-normalized tokens can be held during a write.
        constexpr std::size_t scratch_text = 2 * growth * 2;
        // The duplicate check holds a view of each name, and the text of one that has escapes.
        constexpr std::size_t name = growth * sizeof(std::string_view) + 2 * sizeof(std::string);
        // Folding turns two bytes into three at most.
        constexpr std::size_t folded_byte = growth * 3 / 2 + 1;
        // The index of a manifest.
        constexpr std::size_t tile = growth * sizeof(root_tile);
        // The checked rows, the result's copy and the sorted list of a digest.
        constexpr std::size_t surface = growth * (sizeof(surface_row) + sizeof(root_surface) + sizeof(void*));
        // The parsed domain tags and the digest's sorted list of them.
        constexpr std::size_t tag = growth * sizeof(std::optional<std::string>) + sizeof(void*);
        // The start and the end of a container that later passes step over.
        constexpr std::size_t span = growth * 2 * sizeof(std::uint32_t);
        // The sorted list of a digest holds each asset's id, place in the file and value.
        constexpr std::size_t asset =
            growth * (sizeof(std::optional<std::string>) + sizeof(json_value) + sizeof(std::size_t));
        // The patch reader caps its own storage at 128 bytes per byte of payload and 8 KiB. Its parser and the
        // two payload copies stay within as much again as 32 bytes per byte.
        constexpr std::size_t patch_byte = 128 + 32;
        constexpr std::size_t patch = 8'192;
        // A directory page is held by the manifest index, its ordered copy, its lookup and the result.
        constexpr std::size_t page_hash = 65;
        constexpr std::size_t page = 8 * (sizeof(directory_page_ref) + page_hash);
        constexpr std::size_t copied = growth * sizeof(std::pair<std::string, json_value>) +
                                       2 * sizeof(form_writer::member) + 2 * sizeof(std::string);
        constexpr std::size_t text_copies = 4;
        return file_bytes + 1 + fixed +
               hash_buffers * growth * (hash_piece + escaped_pair * longest_token_bytes + delimiters) +
               scratch_text * longest_token_bytes + growth * field_path_bytes + names_of_largest_object * name +
               growth * escaped_name_bytes + tiles * tile + tile_hash_bytes + surfaces * surface + domain_tags * tag +
               assets * asset + text_copies * retained_text_bytes + patches * patch + patch_bytes * patch_byte +
               pages * page + copied_members * copied + growth * copied_name_bytes + listed_containers * span +
               folded_name_bytes * folded_byte;
    }
};

// Reads once beside the text and checks what the read held at its peak.
void check_bound(const std::string& text, root_options options, memory_terms terms, bool refused = false) {
    terms.file_bytes = text.size();
    khaoz::worlddata::json::token_reader tokens(text);
    terms.listed_containers = json_spans(tokens).size();
    CAPTURE(text.size());
    (void)read_map_root(text, options);
    const auto live = test::live_bytes();
    test::reset_peak_bytes();
    std::ptrdiff_t held;
    bool was_refused;
    {
        const auto result = read_map_root(text, options);
        held = test::peak_bytes() - live;
        was_refused = std::holds_alternative<refusal>(result);
    }
    const auto after = test::live_bytes();
    const auto ceiling = terms.bound();
    CAPTURE(held);
    CAPTURE(ceiling);
    // A read that stops early proves nothing about what a whole one holds.
    CHECK(was_refused == refused);
    CHECK(static_cast<std::size_t>(held) <= ceiling);
    CHECK(after == live);
}

std::string patch_at(int slot) {
    return R"({"key":{"surfaceId":"a","slotX":")" + std::to_string(slot) +
           R"(","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=",)"
           R"("presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
}

std::string surface_named(const std::string& id) {
    const std::string unit = R"({"numerator":1,"denominator":1})";
    return R"({"id":")" + id + R"(","frame":{"cellUnitMetres":)" + unit + R"(,"heightUnitMetres":)" + unit +
           R"(,"rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native",)"
           R"("semanticSha256":")" +
           std::string(64, 'a') + R"("})";
}

} // namespace

TEST_SUITE_BEGIN("map_root_allocations");

TEST_CASE("counted bytes are those asked for") {
    constexpr std::ptrdiff_t asked = 1'000;
    const auto live = test::live_bytes();
    test::reset_peak_bytes();
    void* const block = ::operator new(asked);
    const auto held = test::live_bytes() - live;
#ifdef KHAOZ_TEST_ADDRESS_SANITIZER
    const bool guarded = __asan_address_is_poisoned(static_cast<const std::byte*>(block) - 1) != 0;
#endif
    ::operator delete(block);
    const auto after = test::live_bytes() - live;
    const auto peak = test::peak_bytes() - live;
    CHECK(held == asked);
    CHECK(after == 0);
    CHECK(peak == asked);
#ifdef KHAOZ_TEST_ADDRESS_SANITIZER
    CHECK(guarded);
#endif

    // The forms with nothrow and with a size share the header. An aligned block has its own pair and never meets it.
    void* const quiet = ::operator new(asked, std::nothrow);
    ::operator delete(quiet, std::nothrow);
    void* const sized = ::operator new(asked);
    ::operator delete(sized, static_cast<std::size_t>(asked));
    constexpr std::align_val_t wide{64};
    void* const aligned = ::operator new(asked, wide);
    ::operator delete(aligned, wide);

    // An array has to be counted under the address sanitizer too, or no sweep there ever fails one.
    const auto before = test::scalar_allocations();
    void* const array = ::operator new[](asked);
    const auto counted = test::scalar_allocations() - before;
    const auto array_held = test::live_bytes() - live;
    ::operator delete[](array);
    CHECK(counted == 1);
    CHECK(array_held == asked);
    const auto left = test::live_bytes() - live;
    CHECK(left == 0);
}

TEST_CASE("refusal storage reports allocation failure and releases partial copies") {
    const refusal original = refusal(refusal_reason::schema_value_required).field_path("$.id").index(4);
    bool clean = true;
    test::fail_each_allocation([] {},
                               [&] {
                                   const auto live = test::live_allocations();
                                   refusal copy = original;
                                   copy.source_name("document");
                                   const bool exhausted = copy.reason == refusal_reason::out_of_memory;
                                   copy = refusal(refusal_reason::out_of_memory).field_path("$.unused");
                                   clean &= test::live_allocations() == live;
                                   return exhausted;
                               });
    CHECK(clean);
    CHECK(original.field_path().view() == "$.id");
    CHECK(original.index() == 4);

    test::fail_allocation_after(0);
    const refusal exhausted = refusal(refusal_reason::out_of_memory).field_path("$.unused");
    const bool allocated = !test::allocation_failure_pending();
    test::cancel_allocation_failure();
    CHECK_FALSE(allocated);
    CHECK_FALSE(exhausted.has(refusal_field::field_path));
}

TEST_CASE("a read holds no more beside the file than the stated bound") {
    // A large comment leaves only the text itself to grow, so a second copy of the file would exceed the bound.
    check_bound(std::string(head) + R"("terrain":{}} /*)" + std::string(4U << 20U, 'x') + "*/",
                {root_form::document, {}}, {});

    constexpr int tiles = 20'000;
    std::string manifest = std::string(head) + R"("terrain":{},"tiles":[)";
    for (int i = 0; i < tiles; ++i)
        manifest += R"({"x":)" + std::to_string(i) + R"(,"z":0,"hash":")" + std::string(64, 'b') + R"("},)";
    constexpr int pages = 1'000;
    manifest += R"(],"surfaces":[)" + surface_named("a") + R"(],"surfaceStorage":[)";
    for (int i = 0; i < pages; ++i)
        manifest += R"({"surfaceId":"a","covers":{"minX":)" + std::to_string(i) + R"(,"minZ":0,"maxXExclusive":)" +
                    std::to_string(i + 1) + R"(,"maxZExclusive":1},"sha256":")" + std::string(64, 'c') + R"("},)";
    memory_terms indexed;
    indexed.pages = pages;
    indexed.surfaces = 1;
    indexed.longest_token_bytes = 64;
    indexed.names_of_largest_object = 8;
    indexed.tiles = tiles;
    indexed.tile_hash_bytes = static_cast<std::size_t>(tiles) * 2 * 65;
    check_bound(manifest + "]}", {root_form::manifest, {}}, indexed);

    constexpr int surfaces = 2'000;
    constexpr int patches = 64;
    std::string map = std::string(head) + R"("terrain":{},"surfaces":[)" + surface_named("a");
    for (int i = 1; i < surfaces; ++i)
        map += "," + surface_named("s" + std::to_string(i));
    map += R"(],"surfacePatches":[)";
    std::size_t payload = 0;
    for (int i = 0; i < patches; ++i) {
        const auto patch = patch_at(i);
        payload += patch.size();
        map += patch + ",";
    }
    memory_terms surfaced;
    surfaced.longest_token_bytes = 64;
    surfaced.names_of_largest_object = 16;
    surfaced.surfaces = surfaces;
    surfaced.patches = patches;
    surfaced.patch_bytes = payload;
    check_bound(map + "]}", {root_form::document, {}}, surfaced);

    constexpr int tags = 50'000;
    std::string tagged = surface_named("a");
    tagged.pop_back();
    tagged += R"(,"indoorSpan":{"id":"i","parentSpace":{"id":"r","anchor":{"surfaceId":"a","slotX":"0","slotZ":"0"}},)"
              R"("lowerOffsetUnits":0,"upperOffsetUnits":1,"domainTags":[)";
    for (int i = 0; i < tags; ++i)
        tagged += R"("",)";
    memory_terms spanned;
    spanned.longest_token_bytes = 64;
    spanned.names_of_largest_object = 16;
    spanned.surfaces = 1;
    spanned.domain_tags = tags;
    check_bound(std::string(head) + R"("terrain":{},"surfaces":[)" + tagged + "]}}]}", {root_form::document, {}},
                spanned);

    constexpr int names = 50'000;
    std::string wide = std::string(head) + R"("terrain":{})";
    for (int i = 0; i < names; ++i)
        wide += R"(,"n)" + std::to_string(i) + R"(":0)";
    memory_terms broad;
    broad.names_of_largest_object = names + 8;
    check_bound(wide + "}", {root_form::document, {}}, broad, true);

    std::string folded = std::string(head) + R"("terrain":{})";
    memory_terms spelled;
    spelled.names_of_largest_object = names + 8;
    for (int i = 0; i < names; ++i) {
        const auto name = "\xc9\x90\xc3\x89" + std::to_string(i);
        folded += ",\"" + name + "\":0";
        spelled.folded_name_bytes += name.size();
    }
    check_bound(folded + "}", {root_form::document, {}}, spelled, true);

    constexpr int assets = 5'000;
    std::string listed = std::string(head) + R"("terrain":{},"nativeAssets":[)";
    for (int i = 0; i < assets; ++i)
        listed += R"({"id":")" + std::to_string(i) + R"(","path":"p","sha256":"s","payloadVersion":1},)";
    memory_terms stored;
    stored.longest_token_bytes = 64;
    stored.names_of_largest_object = 8;
    stored.assets = assets;
    check_bound(listed + "]}", {root_form::document, {}}, stored);

    std::string own = std::string(head) + R"("terrain":{"features":[{"type":"custom")";
    for (int i = 0; i < names; ++i)
        own += R"(,"n)" + std::to_string(i) + R"(":0)";
    memory_terms copying;
    copying.longest_token_bytes = 8;
    copying.names_of_largest_object = names + 8;
    copying.copied_members = names;
    constexpr std::array<std::string_view, 1> registered{"custom"};
    check_bound(own + "}]}}", {root_form::document, registered}, copying);
}

TEST_CASE("the memory bound covers long member names in an open feature") {
    constexpr int count = 256;
    const std::string prefix = "\\u006e" + std::string(8'192, 'a');
    std::string text = std::string(head) + R"("terrain":{"features":[{"type":"custom")";
    memory_terms copying;
    copying.names_of_largest_object = count + 1;
    copying.copied_members = count + 1;
    for (int i = 0; i < count; ++i) {
        const auto name = prefix + std::to_string(i);
        copying.longest_token_bytes = std::max(copying.longest_token_bytes, name.size());
        copying.escaped_name_bytes += name.size() + 1;
        copying.copied_name_bytes += name.size() + 1;
        text += ",\"" + name + "\":0";
    }
    copying.field_path_bytes = copying.longest_token_bytes + std::string_view("$.terrain.features[0].").size();
    constexpr std::array<std::string_view, 1> registered{"custom"};
    check_bound(text + "}]}}", {root_form::document, registered}, copying);
}

TEST_CASE("a whole map reports every failed allocation") {
    const std::string digest(64, 'a');
    const std::string unit = R"({"numerator":1,"denominator":1})";
    const std::string text =
        std::string(head) +
        R"("terrain":{"features":[{"type":"lake","radius":2}]},"regions":[{"name":"r","shape":{"type":"disc"}}],)"
        R"("supportRecipe":"LegacyXzCallbackV1","nativeAssets":[{"id":"z","path":"p","sha256":"s","payloadVersion":1}],)"
        R"("surfaces":[{"id":"a","frame":{"cellUnitMetres":)" +
        unit + R"(,"heightUnitMetres":)" + unit + R"(,"rowDirection":"PositiveZ","datum":"WorldY0"},)" +
        R"("role":"SupportFloor","presencePolicy":"Native","semanticSha256":")" + digest + R"("}],)" +
        R"("surfacePatches":[{"key":{"surfaceId":"a","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,)"
        R"("depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
        R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]}]})";
    fail_each_allocation(text, root_form::document);
}

TEST_CASE("a manifest reports every failed allocation") {
    const std::string digest(64, 'b');
    const std::string text = std::string(head) + R"("terrain":{},"tiles":[{"x":1,"z":0,"hash":")" + digest +
                             R"("},{"x":0,"z":0,"hash":")" + digest + R"("}]})";
    fail_each_allocation(text, root_form::manifest);
}

TEST_CASE("a refused map reports every failed allocation") {
    const std::string text = std::string(head) + R"("terrain":{},"a member name that the schema does not know":1})";
    fail_each_allocation(text, root_form::document);
    fail_each_allocation(std::string(head) +
                             R"("surfacePatches":[{"key":{"surfaceId":"a","slotX":false,"slotZ":"0"}}]})",
                         root_form::document);
}

TEST_SUITE_END();
