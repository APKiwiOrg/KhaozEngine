#include "nav_corpus_reader.hpp"
#include "nav_test_fixture.hpp"

#include <array>
#include <bit>
#include <cstdlib>
#include <filesystem>
#include <iostream>
#include <map>
#include <string>

using namespace khaoz::worlddata::nav;

namespace {

std::filesystem::path environment_path(const char* name) {
#if defined(_MSC_VER)
    char* raw = nullptr;
    std::size_t size = 0;
    if (_dupenv_s(&raw, &size, name) != 0 || raw == nullptr)
        return {};
    const std::unique_ptr<char, decltype(&std::free)> held(raw, std::free);
    return held.get();
#else
    const char* value = std::getenv(name);
    return value ? value : "";
#endif
}

uint8_t waypoint_kind(incoming_edge edge) {
    if (edge == incoming_edge::hop)
        return 1;
    return edge == incoming_edge::drop ? 2 : 0;
}

void verify(const search_result& actual, const nav_corpus::path_answer& expected) {
    CHECK(actual.state == search_state::ready);
    CHECK(actual.status == expected.status);
    CHECK(actual.expanded == expected.expanded);
    CHECK(actual.certified == expected.certified);
    CHECK(std::bit_cast<uint64_t>(actual.price) == expected.price_bits);
    REQUIRE(actual.route.size() == expected.raw.size());
    for (std::size_t i = 0; i < actual.route.size(); ++i) {
        const auto& step = actual.route[i];
        const auto& recorded = expected.raw[i];
        CAPTURE(i);
        CHECK(std::bit_cast<uint32_t>(step.x) == recorded.x_bits);
        CHECK(std::bit_cast<uint32_t>(step.z) == recorded.z_bits);
        CHECK(step.cell.layer == recorded.layer);
        CHECK(waypoint_kind(step.incoming) == recorded.kind);
    }
}

std::size_t replay(const std::filesystem::path& path, std::array<bool, 4>& sliced) {
    INFO(path.filename().string());
    auto corpus = nav_corpus::read(path);
    nav_test::token map_token;
    const auto descriptor = corpus.descriptor();
    REQUIRE(khaoz_nav_map_create(&descriptor, &map_token.value) == KHAOZ_OK);
    std::map<uint32_t, nav_test::token> views;
    search_workspace workspace;
    ground_search search(workspace);
    for (std::size_t i = 0; i < corpus.paths.size(); ++i) {
        CAPTURE(i);
        const auto& path = corpus.paths[i];
        const auto held = [&] {
            if (!path.exclusions)
                return map_token.hold();
            auto [entry, inserted] = views.try_emplace(path.exclusions);
            if (inserted)
                REQUIRE(khaoz_nav_map_exclude(map_token.value, path.exclusions, &entry->second.value) == KHAOZ_OK);
            return entry->second.hold();
        }();

        search_work unlimited{};
        search.begin(*held, path.request);
        search.run(0, &unlimited);
        verify(search.result(), path.answer);
        const auto sliced_replay = [&](uint64_t quota, const search_work& expected) {
            CAPTURE(quota);
            search_work actual{};
            search.begin(*held, path.request);
            while (search.result().state == search_state::work_limit)
                REQUIRE(search.run(quota, &actual) != 0);
            verify(search.result(), path.answer);
            for (std::size_t kind = 0; kind < actual.size(); ++kind) {
                CAPTURE(kind);
                CHECK(actual[kind] == expected[kind]);
            }
        };
        for (const auto& recorded : path.answer.slices)
            sliced_replay(recorded.quota, recorded.work);

        auto& first = sliced[static_cast<std::size_t>(path.request.goal.kind)];
        if (!first && path.answer.status == search_status::complete && path.answer.expanded > 1) {
            for (const auto quota : {1, 7, 193})
                sliced_replay(static_cast<uint64_t>(quota), unlimited);
            first = true;
        }
    }
    return corpus.paths.size();
}

} // namespace

TEST_SUITE("nav_search_corpus") {

    TEST_CASE("all recorded ground searches keep prices raw routes expansions certificates and work") {
        auto folder = environment_path("KHAOZ_GROUND_CORPUS_SETS");
        if (folder.empty())
            folder = ".";
        std::array<bool, 4> sliced{};
        std::size_t files = 0;
        std::size_t paths = 0;
        for (const auto& entry : std::filesystem::directory_iterator(folder)) {
            if (entry.path().extension() != ".kenc")
                continue;
            paths += replay(entry.path(), sliced);
            ++files;
        }
        CHECK(files == 12);
        CHECK(paths == 272);
        for (const bool tested : sliced)
            CHECK(tested);
        std::cout << "KENC fixture_paths=" << paths << '\n';
        if (const auto path = environment_path("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty()) {
            const auto private_paths = replay(path, sliced);
            CHECK(private_paths == 500);
            std::cout << "KENC private_paths=" << private_paths << '\n';
        }
    }
}
