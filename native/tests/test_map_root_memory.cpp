#include "counted_allocations.hpp"
#include "worlddata/map/map_root.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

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

const std::string head = R"("formatVersion":9,"id":"a map with a name too long to stay inside the string",)";

} // namespace

TEST_SUITE_BEGIN("map_root_allocations");

TEST_CASE("a whole map reports every failed allocation") {
    const std::string digest(64, 'a');
    const std::string unit = R"({"numerator":1,"denominator":1})";
    const std::string text =
        "{" + head +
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
    const std::string text = "{" + head + R"("terrain":{},"tiles":[{"x":1,"z":0,"hash":")" + digest +
                             R"("},{"x":0,"z":0,"hash":")" + digest + R"("}]})";
    fail_each_allocation(text, root_form::manifest);
}

TEST_CASE("a refused map reports every failed allocation") {
    const std::string text = "{" + head + R"("terrain":{},"a member name that the schema does not know":1})";
    fail_each_allocation(text, root_form::document);
}

TEST_SUITE_END();
