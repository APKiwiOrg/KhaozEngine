#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/asset_requests.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstddef>
#include <iostream>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>

#include <variant>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
namespace allocation = khaoz::test;

std::span<const std::byte> bytes(std::string_view input) noexcept { return std::as_bytes(std::span(input)); }

struct manifest_source {
    std::string text;
    std::string hash;

    explicit manifest_source(std::string input) : text(std::move(input)), hash(hex_text(sha256(bytes(text)))) {}

    [[nodiscard]] std::array<std::optional<asset_reference_input>, 1> roots() const noexcept {
        return {asset_reference_input{"manifest with a pathname", "resource bytes are borrowed", hash, 1}};
    }
};

std::string manifest(std::string_view children) {
    return std::string(R"({"payloadVersion":1,"assets":[],"resources":[)").append(children).append("]}");
}

template <typename Read> void sweep(Read read) {
    REQUIRE_FALSE(read());
    std::ptrdiff_t live = 0;
    bool leaked = false;
    allocation::fail_each_allocation([&] { live = allocation::live_allocations(); },
                                     [&] {
                                         const bool outcome = read();
                                         leaked = leaked || allocation::live_allocations() != live;
                                         return outcome;
                                     });
    CHECK_FALSE(leaked);
}

bool out_of_memory(const refusal* error) noexcept { return error && error->reason == refusal_reason::out_of_memory; }

} // namespace

TEST_CASE("failed allocation leaves no manifest or registered request draft" *
          doctest::test_suite("map_asset_allocations")) {
    const manifest_source source(manifest(
        R"({"reference":{"id":"a long resource name","path":"a path that needs heap space","sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","payloadVersion":1},"kind":"Mesh","dependencies":["a long dependency name"]})"));
    sweep([&] {
        const auto result = read_asset_manifest(bytes(source.text), "manifest");
        return out_of_memory(std::get_if<refusal>(&result));
    });
    const auto roots = source.roots();
    sweep([&] {
        asset_requests requests(roots);
        return out_of_memory(requests.failure());
    });
    sweep([&] {
        auto error = check_asset_reference(asset_reference_input{"", "/unused", source.hash, 1},
                                           "$.an input path long enough to require an allocation");
        return error && out_of_memory(&*error);
    });
}

TEST_CASE("failed allocation during graph verification never publishes a partial closure" *
          doctest::test_suite("map_asset_allocations")) {
    const auto leaf_hash = hex_text(sha256(bytes("leaf")));
    const std::string resource = std::string(R"({"reference":{"id":"leaf","path":"leaf","sha256":")")
                                     .append(leaf_hash)
                                     .append(R"(","payloadVersion":1},"kind":"Mesh","dependencies":[)");
    for (bool cycle : {false, true}) {
        const manifest_source source(manifest(resource + (cycle ? "\"leaf\"]}" : "]}")));
        const auto roots = source.roots();
        bool partial = false;
        auto run = [&](asset_requests& requests) {
            if (!requests.requests().empty())
                requests.answer(bytes(source.text));
            if (!requests.requests().empty())
                requests.answer(bytes("leaf"));
        };
        asset_requests clean(roots);
        run(clean);
        CHECK(static_cast<bool>(clean.graph()) == !cycle);
        if (cycle) {
            REQUIRE(clean.failure());
            CHECK(clean.failure()->reason == refusal_reason::asset_dependency_cycle);
        }
        sweep([&] {
            asset_requests requests(roots);
            run(requests);
            const bool failed = out_of_memory(requests.failure());
            partial = partial || (failed && (requests.graph() || !requests.requests().empty()));
            return failed;
        });
        CHECK_FALSE(partial);
    }
}

TEST_CASE("a resource that is only checked leaves no copy in the graph" *
          doctest::test_suite("map_asset_allocations")) {
    const std::string mesh(std::size_t{1} << 20U, 'm');
    const manifest_source source(manifest(std::string(R"({"reference":{"id":"mesh","path":"mesh","sha256":")")
                                              .append(hex_text(sha256(bytes(mesh))))
                                              .append(R"(","payloadVersion":1},"kind":"Mesh","dependencies":[]})")));
    const auto roots = source.roots();
    const auto before = allocation::live_bytes();
    std::shared_ptr<const asset_graph> graph;
    {
        asset_requests requests(roots);
        requests.answer(bytes(source.text));
        requests.answer(bytes(mesh));
        graph = requests.graph();
    }
    REQUIRE(graph);
    CHECK(allocation::live_bytes() - before < static_cast<std::ptrdiff_t>(mesh.size()));
}

TEST_CASE("repeated declared dependencies stay authored while one graph edge is verified" *
          doctest::test_suite("map_asset_allocations")) {
    constexpr std::size_t target_bytes = std::size_t{16} * 1024 * 1024;
    const bool report = map_trace::environment("KE_MEASURE_ASSET_MANIFEST").has_value();
    const auto leaf_hash = hex_text(sha256(bytes("leaf")));
    const std::string reference = R"({"id":"l","path":"leaf","sha256":")" + leaf_hash + R"(","payloadVersion":1})";
    std::string rows = "{\"reference\":" + reference + ",\"kind\":\"Mesh\",\"dependencies\":[]},";
    rows += "{\"reference\":{\"id\":\"a\",\"path\":\"leaf\",\"sha256\":\"" + leaf_hash +
            "\",\"payloadVersion\":1},\"kind\":\"Mesh\",\"dependencies\":[\"l\"";
    const std::size_t count = report ? (target_bytes - rows.size() - 64) / 4 : 64;
    rows.reserve(rows.size() + count * 4 + 2);
    for (std::size_t index = 1; index < count; ++index)
        rows += ",\"l\"";
    const manifest_source source(manifest(rows + "]}"));
    const auto roots = source.roots();
    const auto baseline = allocation::live_bytes();
    allocation::reset_peak_bytes();
    const auto before = std::chrono::steady_clock::now();
    asset_requests requests(roots);
    REQUIRE(requests.requests().size() == 1);
    requests.answer(bytes(source.text));
    REQUIRE(requests.requests().size() == 1);
    requests.answer(bytes("leaf"));
    REQUIRE(requests.requests().size() == 1);
    requests.answer(bytes("leaf"));
    const auto elapsed = std::chrono::duration<double>(std::chrono::steady_clock::now() - before);
    const auto peak = allocation::peak_bytes() - baseline;
    const auto graph = requests.graph();
    REQUIRE(graph);
    REQUIRE(graph->find_resource("a"));
    CHECK(graph->find_resource("a")->declaration().dependencies.size() == count);
    if (report)
        std::cout << "asset input=" << source.text.size() << " peak additional heap=" << peak
                  << " seconds=" << elapsed.count() << '\n';
}
