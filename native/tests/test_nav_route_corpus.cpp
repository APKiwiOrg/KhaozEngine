#include "nav_corpus_reader.hpp"
#include "nav_route_fixture.hpp"

#include <array>
#include <bit>
#include <cmath>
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

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): View then search, as the question declares them.
khaoz_nav_question recorded_question(const nav_corpus::path_question& path, khaoz_worldstore_token view,
                                     khaoz_worldstore_token search, float radius) {
    const auto& request = path.request;
    const auto& goal = request.goal;
    khaoz_nav_question question{};
    question.view = view;
    question.search = search;
    question.start = request.start;
    question.radius = radius;
    question.goal = {goal.anchor,
                     goal.extent,
                     goal.target,
                     goal.target_radius,
                     goal.half_extents,
                     goal.target_half_height,
                     goal.yaw_cosine,
                     goal.yaw_sine,
                     goal.range,
                     goal.body_radius,
                     goal.body_half_height,
                     0,
                     0,
                     static_cast<uint8_t>(goal.kind),
                     {}};
    question.cell_limit = request.cell_limit;
    question.walk_only = static_cast<uint8_t>(request.walk_only);
    question.straighten = static_cast<uint8_t>(path.straighten);
    return question;
}

void verify(const nav_test::reply& actual, const nav_corpus::path_answer& expected) {
    const auto& answer = actual.answer;
    REQUIRE(answer.state == KHAOZ_NAV_STATE_READY);
    CHECK(answer.status == static_cast<uint8_t>(expected.status));
    CHECK(answer.expanded_cells == expected.expanded);
    CHECK(answer.certified == static_cast<uint8_t>(expected.certified));
    CHECK(std::bit_cast<uint64_t>(answer.price) == expected.price_bits);
    CHECK(answer.raw_waypoint_count == expected.raw.size());
    CHECK(answer.straightened == static_cast<uint8_t>(expected.final_route.size() != expected.raw.size()));
    REQUIRE(actual.route.size() == expected.final_route.size());
    for (std::size_t i = 0; i < actual.route.size(); ++i) {
        const auto& step = actual.route[i];
        const auto& recorded = expected.final_route[i];
        CAPTURE(i);
        CHECK(std::bit_cast<uint32_t>(step.x) == recorded.x_bits);
        CHECK(std::bit_cast<uint32_t>(step.z) == recorded.z_bits);
        CHECK(step.layer == recorded.layer);
        CHECK(step.kind == recorded.kind);
    }
}

khaoz_worldstore_token view_of(khaoz_worldstore_token map, uint32_t exclusions,
                               std::map<uint32_t, nav_test::token>& views) {
    if (!exclusions)
        return map;
    auto [entry, inserted] = views.try_emplace(exclusions);
    if (inserted)
        REQUIRE(khaoz_nav_map_exclude(map, exclusions, &entry->second.value) == KHAOZ_OK);
    return entry->second.value;
}

struct tally {
    std::size_t paths{}, sliced{}, sliced_straightened{}, neighbours{};
    route_work at_one{};
};

struct sliced_reply {
    nav_test::reply last;
    uint32_t calls{};
    uint64_t spent{};
    route_work work{};
};

sliced_reply in_slices(khaoz_nav_question question, const nav_test::search_token& search, uint32_t quota) {
    sliced_reply result;
    const auto query = search.hold();
    query->meter(&result.work);
    question.work_limit = quota;
    do {
        result.last = nav_test::ask(question, 8192);
        result.spent += result.last.answer.work_spent;
        ++result.calls;
        question.resume = 1;
        if (result.last.answer.state == KHAOZ_NAV_STATE_WORK_LIMIT)
            REQUIRE(result.last.answer.work_spent != 0);
    } while (result.last.answer.state == KHAOZ_NAV_STATE_WORK_LIMIT);
    query->meter(nullptr);
    return result;
}

// A recorded route proves that its start is admitted, and its first walked waypoint neighbours the start cell.
void verify_start(const nav_corpus::corpus& corpus, const nav_corpus::path_question& path, khaoz_worldstore_token view,
                  tally& total) {
    khaoz_nav_cell cell{};
    uint8_t admitted = 0;
    REQUIRE(khaoz_nav_find_starts(view, &path.request.start, 1, 0.0F, 0.0F, &cell, &admitted) == KHAOZ_OK);
    if (path.answer.raw.empty())
        return;
    CHECK(admitted == 1);
    REQUIRE(cell.layer >= 0);
    const auto& first = path.answer.raw.front();
    if (first.kind != KHAOZ_NAV_WAYPOINT_WALK || first.layer != cell.layer)
        return;
    const auto& grid = corpus.layers[static_cast<std::size_t>(cell.layer)];
    const auto along = [&](uint32_t bits, float origin) {
        return static_cast<int32_t>(std::floor((std::bit_cast<float>(bits) - origin) / grid.cell_size));
    };
    CHECK(std::abs(along(first.x_bits, grid.origin_x) - cell.x) <= 1);
    CHECK(std::abs(along(first.z_bits, grid.origin_z) - cell.z) <= 1);
    ++total.neighbours;
}

// Recorded walk answers admit both ends, and a point that the footprint refuses admits no body.
void verify_admissions(const nav_corpus::corpus& corpus, khaoz_worldstore_token map,
                       std::map<uint32_t, nav_test::token>& views) {
    for (const auto& question : corpus.segments) {
        const bool walked = question.kind == nav_corpus::question_kind::walk && question.allowed;
        const bool refused = question.kind == nav_corpus::question_kind::point && !question.allowed;
        if (!walked && !refused)
            continue;
        const std::array ends{question.segment.from, question.segment.to};
        std::array<khaoz_nav_cell, 2> cells{};
        std::array<uint8_t, 2> admitted{};
        REQUIRE(khaoz_nav_find_starts(view_of(map, question.exclusions, views), ends.data(), 2, 0.0F, 0.0F,
                                      cells.data(), admitted.data()) == KHAOZ_OK);
        CHECK((admitted[0] == KHAOZ_NAV_VERDICT_YES) == walked);
        CHECK((admitted[1] == KHAOZ_NAV_VERDICT_YES) == walked);
    }
}

void replay(const std::filesystem::path& file, bool at_quota_one, tally& total) {
    INFO(file.filename().string());
    auto corpus = nav_corpus::read(file);
    nav_test::token map;
    const auto descriptor = corpus.descriptor();
    REQUIRE(khaoz_nav_map_create(&descriptor, &map.value) == KHAOZ_OK);
    std::map<uint32_t, nav_test::token> views;
    const nav_test::search_token search;
    const auto radius = static_cast<float>(corpus.body.radius);
    for (std::size_t i = 0; i < corpus.paths.size(); ++i) {
        CAPTURE(i);
        const auto& path = corpus.paths[i];
        const auto view = view_of(map.value, path.exclusions, views);
        verify_start(corpus, path, view, total);
        const auto question = recorded_question(path, view, search.value, radius);
        verify(nav_test::ask(question, 8192), path.answer);

        for (const auto& recorded : path.answer.slices) {
            CAPTURE(recorded.quota);
            const auto sliced = in_slices(question, search, recorded.quota);
            verify(sliced.last, path.answer);
            CHECK(sliced.calls == recorded.calls);
            uint64_t units = 0;
            for (std::size_t kind = 0; kind < sliced.work.size(); ++kind) {
                CAPTURE(kind);
                CHECK(sliced.work[kind] == recorded.route[kind]);
                units += recorded.route[kind];
            }
            CHECK(sliced.spent == units);
        }
        if (!path.answer.slices.empty()) {
            ++total.sliced;
            total.sliced_straightened += path.straighten ? 1 : 0;
        }
        if (at_quota_one) {
            const auto stepped = in_slices(question, search, 1);
            verify(stepped.last, path.answer);
            for (std::size_t kind = 0; kind < stepped.work.size(); ++kind)
                total.at_one[kind] += stepped.work[kind];
        }
    }
    verify_admissions(corpus, map.value, views);
    total.paths += corpus.paths.size();
}

} // namespace

TEST_SUITE("nav_route_corpus") {

    TEST_CASE("the batch call gives every recorded route, price, expansion, proof and sliced work") {
        auto folder = environment_path("KHAOZ_GROUND_CORPUS_SETS");
        if (folder.empty())
            folder = ".";
        tally total;
        std::size_t files = 0;
        for (const auto& entry : std::filesystem::directory_iterator(folder)) {
            if (entry.path().extension() != ".kenc")
                continue;
            replay(entry.path(), true, total);
            ++files;
        }
        CHECK(files == 12);
        CHECK(total.paths == 272);
        CHECK(total.sliced == 98);
        CHECK(total.sliced_straightened > 0);
        CHECK(total.neighbours > 0);
        // Every stage stopped at least once. The sparse workspace never clears stamps.
        for (std::size_t kind = 0; kind < total.at_one.size(); ++kind) {
            CAPTURE(kind);
            CHECK((total.at_one[kind] != 0) == (kind != static_cast<std::size_t>(search_phase::unused_wrap)));
        }
        std::cout << "KENC route fixture_paths=" << total.paths << " sliced=" << total.sliced << '\n';
        if (const auto path = environment_path("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty()) {
            tally measured;
            replay(path, false, measured);
            CHECK(measured.paths == 500);
            CHECK(measured.sliced == 50);
            std::cout << "KENC route private_paths=" << measured.paths << " sliced=" << measured.sliced << '\n';
        }
    }
}
