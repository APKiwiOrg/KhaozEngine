#include "nav_corpus_reader.hpp"
#include "nav_test_fixture.hpp"
#include "worlddata/nav/search_topology.hpp"

#include <bit>
#include <chrono>
#include <cstdlib>
#include <iostream>

using namespace khaoz::worlddata::nav;

namespace {

using clock_type = std::chrono::steady_clock;

std::filesystem::path private_corpus() {
#if defined(_MSC_VER)
    char* value = nullptr;
    std::size_t size = 0;
    if (_dupenv_s(&value, &size, "KHAOZ_GROUND_CORPUS_NATIVE_REAL") != 0 || !value)
        return {};
    const std::unique_ptr<char, decltype(&std::free)> held(value, std::free);
    return held.get();
#else
    const auto* value = std::getenv("KHAOZ_GROUND_CORPUS_NATIVE_REAL");
    return value ? value : "";
#endif
}

template <class T> std::vector<T> tiled(const std::vector<T>& source, int width, int height) {
    if (source.empty())
        return {};
    std::vector<T> result;
    result.reserve(4 * source.size());
    for (int row = 0; row < 2 * height; ++row) {
        const auto first = source.begin() + (row % height) * width;
        result.insert(result.end(), first, first + width);
        result.insert(result.end(), first, first + width);
    }
    return result;
}

nav_corpus::corpus four_copies(const nav_corpus::corpus& base) {
    nav_corpus::corpus copies;
    copies.body = base.body;
    copies.layers = base.layers;
    copies.cells.resize(base.cells.size());
    for (std::size_t i = 0; i < base.layers.size(); ++i) {
        auto& grid = copies.layers[i];
        auto& output = copies.cells[i];
        const auto& input = base.cells[i];
        output.clearance = tiled(input.clearance, grid.width, grid.height);
        output.surface = tiled(input.surface, grid.width, grid.height);
        output.resting = tiled(input.resting, grid.width, grid.height);
        output.accepted = tiled(input.accepted, grid.width, grid.height);
        output.exits = tiled(input.exits, grid.width, grid.height);
        grid.width *= 2;
        grid.height *= 2;
    }
    copies.links.reserve(4 * base.links.size());
    for (int row = 0; row < 2; ++row)
        for (int column = 0; column < 2; ++column)
            for (auto link : base.links) {
                const auto& from = base.layers[static_cast<std::size_t>(link.from_layer)];
                const auto& to = base.layers[static_cast<std::size_t>(link.to_layer)];
                link.from_x += column * from.width;
                link.from_z += row * from.height;
                link.to_x += column * to.width;
                link.to_z += row * to.height;
                copies.links.push_back(link);
            }

    copies.capture = base.capture;
    copies.capture.width *= 2;
    copies.capture.height *= 2;
    copies.capture.max_x += static_cast<float>(base.capture.width) * base.capture.cell_size;
    copies.capture.max_z += static_cast<float>(base.capture.height) * base.capture.cell_size;
    copies.starts.reserve(base.starts.size() * 4);
    copies.surfaces.reserve(base.surfaces.size() * 4);
    for (int row = 0; row < copies.capture.height; ++row)
        for (int column = 0; column < copies.capture.width; ++column) {
            const auto at =
                static_cast<std::size_t>(row % base.capture.height) * static_cast<std::size_t>(base.capture.width) +
                static_cast<std::size_t>(column % base.capture.width);
            const auto start = base.starts[at];
            copies.starts.push_back(static_cast<uint32_t>(copies.surfaces.size()));
            copies.surfaces.insert(copies.surfaces.end(), base.surfaces.begin() + start,
                                   base.surfaces.begin() + base.starts[at + 1]);
        }
    copies.starts.push_back(static_cast<uint32_t>(copies.surfaces.size()));
    return copies;
}

struct recorded_route {
    search_state state;
    search_status status;
    uint32_t expanded;
    bool certified;
    uint64_t price_bits;
    struct step {
        node cell;
        uint32_t x_bits, z_bits;
        incoming_edge edge;
        bool operator==(const step&) const = default;
    };
    std::vector<step> route;
    bool operator==(const recorded_route&) const = default;
};

struct readout {
    uint64_t expanded{};
    uint64_t fingerprint{};
    std::size_t bytes{};
    double microseconds{};
};

readout measure(const view& selected, std::span<const nav_corpus::path_question> paths,
                std::vector<recorded_route>* routes = nullptr) {
    search_workspace workspace;
    ground_search search(workspace);
    readout result;
    for (const auto& path : paths) {
        const auto start = clock_type::now();
        search.begin(selected, path.request);
        search.run();
        result.microseconds += std::chrono::duration<double, std::micro>(clock_type::now() - start).count();
        const auto answer = search.result();
        result.expanded += answer.expanded;
        if (routes) {
            recorded_route recorded{answer.state,
                                    answer.status,
                                    answer.expanded,
                                    answer.certified,
                                    std::bit_cast<uint64_t>(answer.price),
                                    {}};
            for (const auto& step : answer.route)
                recorded.route.push_back(
                    {step.cell, std::bit_cast<uint32_t>(step.x), std::bit_cast<uint32_t>(step.z), step.incoming});
            routes->push_back(std::move(recorded));
        }
        const auto add = [&](uint64_t bits) { result.fingerprint = (result.fingerprint ^ bits) * 1099511628211ULL; };
        add(static_cast<uint64_t>(answer.state));
        add(static_cast<uint64_t>(answer.status));
        add(answer.expanded);
        add(answer.certified);
        add(std::bit_cast<uint64_t>(answer.price));
        add(answer.route.size());
        for (const auto& waypoint : answer.route) {
            add(std::bit_cast<uint32_t>(waypoint.x));
            add(std::bit_cast<uint32_t>(waypoint.z));
            add(static_cast<uint32_t>(waypoint.cell.layer));
            add(static_cast<uint64_t>(waypoint.incoming));
        }
    }
    result.bytes = workspace.storage_bytes();
    return result;
}

void print(const char* name, readout result) {
    std::cout << name << " search_us=" << result.microseconds << " expanded=" << result.expanded
              << " us_per_expanded=" << result.microseconds / static_cast<double>(result.expanded)
              << " workspace_bytes=" << result.bytes << " answer_hash=" << result.fingerprint << '\n';
}

} // namespace

TEST_SUITE("nav_search_diagnostic") {

    TEST_CASE("private ground search and four-copy scaling") {
        const auto path = private_corpus();
        if (path.empty())
            return;
        auto corpus = nav_corpus::read(path);
        REQUIRE(corpus.paths.size() == 500);
        auto copies = four_copies(corpus);
        const auto input = corpus.descriptor();
        const auto larger_input = copies.descriptor();
        nav_test::token base, larger, excluded;
        REQUIRE(khaoz_nav_map_create(&input, &base.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_create(&larger_input, &larger.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_exclude(base.value, 4, &excluded.value) == KHAOZ_OK);
        const auto base_view = base.hold();
        const auto larger_view = larger.hold();
        const auto excluded_view = excluded.hold();
        for (int round = 0; round < 3; ++round) {
            search_topology labels;
            const auto start = clock_type::now();
            REQUIRE(labels.build(*base_view->owner));
            const auto elapsed = std::chrono::duration<double, std::milli>(clock_type::now() - start).count();
            std::cout << "round=" << round << " label_ms=" << elapsed << " label_bytes=" << labels.storage_bytes()
                      << '\n';
            std::vector<recorded_route> original_routes, tiled_routes;
            const auto original = measure(*base_view, corpus.paths, round == 0 ? &original_routes : nullptr);
            const auto tiled = measure(*larger_view, corpus.paths, round == 0 ? &tiled_routes : nullptr);
            print("plain", original);
            print("four_copies", tiled);
            print("exclude_4", measure(*excluded_view, corpus.paths));
            CHECK(original_routes == tiled_routes);
            CHECK(original.fingerprint == tiled.fingerprint);
            CHECK(original.expanded == tiled.expanded);
            CHECK(original.bytes == tiled.bytes);
        }
    }
}
