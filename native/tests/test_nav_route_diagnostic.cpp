#include "nav_corpus_reader.hpp"
#include "nav_route_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cstdlib>
#include <fstream>
#include <iostream>
#include <map>
#include <string>

using namespace khaoz::worlddata::nav;

namespace {

std::string environment(const char* name) {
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

// One line per recorded query: distance, start, goal, then the status, waypoint count and hash of both views.
struct pair_case {
    int metres;
    khaoz_nav_vector from, to;
    std::array<uint32_t, 2> status, count;
    std::array<uint64_t, 2> hash;
};

std::vector<pair_case> read_pairs(const std::string& path) {
    std::ifstream file(path);
    std::vector<pair_case> result;
    pair_case next{};
    std::array<uint32_t, 6> bits{};
    while (file >> next.metres >> bits[0] >> bits[1] >> bits[2] >> bits[3] >> bits[4] >> bits[5] >> next.status[0] >>
           next.count[0] >> next.hash[0] >> next.status[1] >> next.count[1] >> next.hash[1]) {
        next.from = {std::bit_cast<float>(bits[0]), std::bit_cast<float>(bits[1]), std::bit_cast<float>(bits[2])};
        next.to = {std::bit_cast<float>(bits[3]), std::bit_cast<float>(bits[4]), std::bit_cast<float>(bits[5])};
        result.push_back(next);
    }
    return result;
}

uint64_t route_hash(const nav_test::reply& reply) {
    uint64_t hash = 1469598103934665603ULL;
    const auto add = [&](uint32_t value) { hash = (hash ^ value) * 1099511628211ULL; };
    for (const auto& step : reply.route) {
        add(std::bit_cast<uint32_t>(step.x));
        add(std::bit_cast<uint32_t>(step.z));
        add(static_cast<uint32_t>(step.layer));
        add(step.kind);
    }
    return hash;
}

template <class Work> double microseconds(Work work) {
    const auto started = std::chrono::steady_clock::now();
    work();
    return std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - started).count();
}

void report(const char* name, std::vector<double> samples) {
    std::ranges::sort(samples);
    std::cout << name << " smallest " << samples.front() << " median "
              << (samples[(samples.size() - 1) / 2] + samples[samples.size() / 2]) / 2 << '\n';
}

struct real_map {
    nav_test::token map, dry;
    float radius{};
    nav_corpus::corpus corpus;

    explicit real_map(const std::string& path) : corpus(nav_corpus::read(path)) {
        const auto descriptor = corpus.descriptor();
        REQUIRE(khaoz_nav_map_create(&descriptor, &map.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_exclude(map.value, 4, &dry.value) == KHAOZ_OK);
        radius = static_cast<float>(corpus.body.radius);
    }

    [[nodiscard]] khaoz_nav_question question(const pair_case& pair, std::size_t view,
                                              khaoz_worldstore_token search) const {
        auto result = nav_test::point_question(view == 0 ? map.value : dry.value, search, pair.from, pair.to);
        result.radius = radius;
        return result;
    }
};

// One timed round of each distance and view after two warming rounds, in a process of its own.
void time_queries(const real_map& real, const std::vector<pair_case>& pairs) {
    const nav_test::search_token search;
    std::array<khaoz_nav_waypoint, 4096> waypoints{};
    khaoz_nav_answer answer{};
    for (const int metres : {5, 30})
        for (std::size_t view = 0; view < 2; ++view) {
            std::vector<khaoz_nav_question> questions;
            std::size_t differing = 0;
            for (const auto& pair : pairs) {
                if (pair.metres != metres)
                    continue;
                questions.push_back(real.question(pair, view, search.value));
                const auto reply = nav_test::ask(questions.back(), 4096);
                differing += reply.answer.status != pair.status[view] ||
                             reply.answer.waypoint_count != pair.count[view] || route_hash(reply) != pair.hash[view];
            }
            REQUIRE(!questions.empty());
            CHECK(differing == 0);
            for (const bool straighten : {true, false}) {
                for (auto& question : questions)
                    question.straighten = static_cast<uint8_t>(straighten);
                const auto round = [&] {
                    for (const auto& question : questions) {
                        auto batch = nav_test::batch_of(&question, &answer, 1, waypoints.data(), 4096);
                        static_cast<void>(khaoz_nav_find_paths(&batch));
                    }
                };
                round();
                const double spent = microseconds(round);
                std::cout << "ROUND " << metres << ' ' << (view == 0 ? "plain" : "area")
                          << (straighten ? "" : "-search") << ' ' << spent / static_cast<double>(questions.size())
                          << " pairs " << questions.size() << '\n';
            }
        }
}

void time_calls(const real_map& real, const std::vector<pair_case>& pairs) {
    const nav_test::search_token search;
    const auto query = search.hold();
    std::shared_ptr<const view> held;
    REQUIRE(acquire_view(real.map.value, held) == KHAOZ_OK);
    std::vector<khaoz_nav_question> questions;
    for (const auto& pair : pairs)
        if (pair.metres == 5 && questions.size() < 32)
            questions.push_back(real.question(pair, 0, search.value));
    REQUIRE(questions.size() == 32);
    std::vector<khaoz_nav_waypoint> waypoints(8192);
    std::array<khaoz_nav_answer, 32> answers{};
    std::vector<double> alone, together, inside;
    constexpr int repeats = 20;
    for (int sample = 0; sample < 11; ++sample) {
        const double direct = microseconds([&] {
            for (int repeat = 0; repeat < repeats; ++repeat)
                for (const auto& question : questions) {
                    search_goal goal{};
                    goal.anchor = question.goal.anchor;
                    query->begin(*held, {{question.start, goal, question.cell_limit, false}, {}, true});
                    static_cast<void>(query->run(0));
                }
        });
        const double single = microseconds([&] {
            for (int repeat = 0; repeat < repeats; ++repeat)
                for (const auto& question : questions) {
                    auto batch = nav_test::batch_of(&question, answers.data(), 1, waypoints.data(), 8192);
                    static_cast<void>(khaoz_nav_find_paths(&batch));
                }
        });
        const double batched = microseconds([&] {
            for (int repeat = 0; repeat < repeats; ++repeat) {
                auto batch = nav_test::batch_of(questions.data(), answers.data(), 32, waypoints.data(), 8192);
                static_cast<void>(khaoz_nav_find_paths(&batch));
            }
        });
        query->abandon();
        if (sample == 0)
            continue;
        const double count = repeats * 32.0;
        inside.push_back(direct / count);
        alone.push_back(single / count);
        together.push_back(batched / count);
    }
    // A resume of a search that holds nothing runs no search, so what is left is the call and its questions.
    auto idle = questions;
    for (auto& question : idle)
        question.resume = 1;
    std::vector<double> one, many;
    constexpr int idle_repeats = 2000;
    for (int sample = 0; sample < 11; ++sample) {
        const double single = microseconds([&] {
            for (int repeat = 0; repeat < idle_repeats; ++repeat)
                for (const auto& question : idle) {
                    auto batch = nav_test::batch_of(&question, answers.data(), 1, waypoints.data(), 8192);
                    static_cast<void>(khaoz_nav_find_paths(&batch));
                }
        });
        const double batched = microseconds([&] {
            for (int repeat = 0; repeat < idle_repeats; ++repeat) {
                auto batch = nav_test::batch_of(idle.data(), answers.data(), 32, waypoints.data(), 8192);
                static_cast<void>(khaoz_nav_find_paths(&batch));
            }
        });
        if (sample == 0)
            continue;
        one.push_back(single * 1000.0 / (idle_repeats * 32.0));
        many.push_back(batched * 1000.0 / (idle_repeats * 32.0));
    }
    report("CALL no search, one question in each call, in nanoseconds per question", one);
    report("CALL no search, 32 questions in one call, in nanoseconds per question", many);
    report("CALL searches without the call, per question", inside);
    report("CALL one question in each call, per question", alone);
    report("CALL 32 questions in one call, per question", together);
}

void measure_memory(real_map& real, const std::vector<pair_case>& pairs) {
    std::vector<khaoz_nav_question> questions;
    std::map<uint32_t, khaoz_worldstore_token> views{{0, real.map.value}, {4, real.dry.value}};
    std::vector<nav_test::token> owned(8);
    std::size_t used = 0;
    const nav_test::search_token shared;
    for (const auto& pair : pairs)
        for (std::size_t view = 0; view < 2; ++view)
            questions.push_back(real.question(pair, view, shared.value));
    for (const auto& path : real.corpus.paths) {
        auto [entry, inserted] = views.try_emplace(path.exclusions);
        if (inserted) {
            REQUIRE(used < owned.size());
            REQUIRE(khaoz_nav_map_exclude(real.map.value, path.exclusions, &owned[used].value) == KHAOZ_OK);
            entry->second = owned[used++].value;
        }
        const auto& goal = path.request.goal;
        khaoz_nav_question question{};
        question.view = entry->second;
        question.search = shared.value;
        question.start = path.request.start;
        question.radius = real.radius;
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
        question.cell_limit = path.request.cell_limit;
        question.walk_only = static_cast<uint8_t>(path.request.walk_only);
        question.straighten = static_cast<uint8_t>(path.straighten);
        questions.push_back(question);
    }
    std::size_t largest = 0, longest = 0;
    uint64_t most_work = 0;
    for (std::size_t i = 0; i < questions.size(); ++i) {
        const nav_test::search_token fresh;
        auto question = questions[i];
        question.search = fresh.value;
        const auto reply = nav_test::ask(question, 8192);
        const auto bytes = fresh.hold()->storage_bytes();
        largest = std::max(largest, bytes);
        if (reply.answer.work_spent > most_work) {
            most_work = reply.answer.work_spent;
            longest = i;
        }
        static_cast<void>(nav_test::ask(questions[i], 8192));
    }
    const nav_test::search_token fresh;
    auto question = questions[longest];
    question.search = fresh.value;
    const auto reply = nav_test::ask(question, 8192);
    std::cout << "MEMORY queries " << questions.size() << " longest_work " << most_work << " expanded "
              << reply.answer.expanded_cells << " bytes_after_longest " << fresh.hold()->storage_bytes()
              << " largest_of_any_one " << largest << " one_search_after_all " << shared.hold()->storage_bytes()
              << '\n';
}

} // namespace

TEST_SUITE("nav_route_diagnostic") {

    TEST_CASE("measures queries, calls and workspace memory on the private map") {
        const auto map = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL");
        const auto file = environment("KHAOZ_NAV_ROUTE_PAIRS");
        const auto mode = environment("KHAOZ_NAV_ROUTE_MODE");
        if (map.empty() || file.empty() || mode.empty())
            return;
        real_map real(map);
        const auto pairs = read_pairs(file);
        REQUIRE(!pairs.empty());
        if (mode == "round")
            time_queries(real, pairs);
        else if (mode == "calls")
            time_calls(real, pairs);
        else
            measure_memory(real, pairs);
    }
}
