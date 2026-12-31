#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "nav_level_map.hpp"
#include "nav_random_questions.hpp"

#include <array>
#include <bit>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <limits>
#include <map>
#include <random>
#include <string>

namespace {

namespace nav = nav_test::nav;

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

/// The questions of one run and how the answers of the blocks differ.
struct tally {
    std::size_t asked{}, complete{}, partial{}, unreachable{}, refused{}, straightened{}, differing{}, tied{};
    std::size_t expanded{}, certified{};
    std::size_t segments{}, allowed{}, segments_differing{}, starts{}, starts_differing{}, starts_tied{};
};

struct run_size {
    unsigned seed;
    int questions, segments;
};

void ask_routes(nav_test::answer_judge& judge, nav_test::random_questions& random, int questions, tally& result) {
    for (int i = 0; i < questions; ++i) {
        const auto request = random.next();
        const auto areas = random.areas();
        const auto found = judge.compare({request, areas, i % 5 != 0, static_cast<uint32_t>(random.quota())});
        const auto& answer = judge.whole().answer;
        ++result.asked;
        result.refused += static_cast<std::size_t>(answer.state == KHAOZ_NAV_STATE_REFUSED);
        if (answer.state == KHAOZ_NAV_STATE_READY) {
            result.complete += static_cast<std::size_t>(answer.status == KHAOZ_NAV_STATUS_COMPLETE);
            result.partial += static_cast<std::size_t>(answer.status == KHAOZ_NAV_STATUS_PARTIAL);
            result.unreachable += static_cast<std::size_t>(answer.status == KHAOZ_NAV_STATUS_UNREACHABLE);
        }
        result.straightened += answer.straightened;
        result.differing += static_cast<std::size_t>(found.answer);
        result.tied += static_cast<std::size_t>(found.tied);
        result.expanded += static_cast<std::size_t>(found.expanded);
        result.certified += static_cast<std::size_t>(found.certified);
        if (found.answer && result.differing < 4) {
            const auto& other = judge.blocks().answer;
            std::cout << "ANSWERS differ question " << i << " kind " << static_cast<int>(request.goal.kind) << " areas "
                      << areas << " state " << int{answer.state} << '/' << int{other.state} << " reason "
                      << answer.reason << '/' << other.reason << " status " << int{answer.status} << '/'
                      << int{other.status} << " price " << answer.price << '/' << other.price << " length "
                      << answer.waypoint_count << '/' << other.waypoint_count << " start " << request.start.x << ' '
                      << request.start.y << ' ' << request.start.z << '\n';
        }
        if (found.tied)
            std::cout << "ANSWERS tie question " << i << " start " << request.start.x << ' ' << request.start.y << ' '
                      << request.start.z << '\n';
    }
}

tally ask_random(khaoz_worldstore_token map, const nav_test::whole_map& whole, run_size run) {
    nav_test::answer_judge judge(map, whole, nav_test::cut_and_read(whole));
    nav_test::random_questions random(judge.map(), run.seed);
    tally result;
    if (random.empty())
        return result;
    ask_routes(judge, random, run.questions, result);
    constexpr int batch = 500;
    std::vector<khaoz_nav_segment> segments;
    std::vector<khaoz_nav_vector> feet;
    for (const auto rule : {uint32_t{KHAOZ_NAV_SEGMENT_FOOTPRINT}, uint32_t{KHAOZ_NAV_SEGMENT_WALK}})
        for (int asked = 0; asked < run.segments; asked += batch) {
            segments.clear();
            for (int i = 0; i < batch; ++i)
                segments.push_back(random.segment());
            result.segments += segments.size();
            result.segments_differing += judge.compare(segments, random.areas(), rule);
        }
    for (int asked = 0; asked < run.segments; asked += batch) {
        feet.clear();
        for (int i = 0; i < batch; ++i)
            feet.push_back(random.feet());
        result.starts += feet.size();
        result.starts_differing += judge.compare_starts(feet, random.areas(), result.starts_tied);
    }
    result.allowed = judge.allowed_segments();
    return result;
}

/// The largest changes of the height along allowed lines, asked every ten centimetres and every millimetre.
struct walked_heights {
    std::size_t lines{}, points{}, lost{}, elsewhere{};
    float for_ten{}, for_one{}, between_centres{};
};

class height_walker {
  public:
    height_walker(khaoz_worldstore_token map, const nav_test::whole_map& whole, unsigned seed)
        : pieces_(nav_test::cut_and_read(whole)), world_(pieces_), random_(*whole.bodies[0]->owner, seed), map_(map),
          centres_(nav::path_world::create(nav_test::identity_of(pieces_))->centers()) {}

    void walk(int lines) {
        for (int asked = 0; asked < lines; ++asked) {
            const auto segment = random_.segment();
            uint8_t allowed = 0;
            REQUIRE(khaoz_nav_check_segments(map_, KHAOZ_NAV_SEGMENT_WALK, &segment, 1, &allowed) == KHAOZ_OK);
            if (allowed != 0)
                follow(segment);
        }
    }
    [[nodiscard]] const walked_heights& found() const noexcept { return found_; }

  private:
    [[nodiscard]] khaoz_nav_rest rest_at(khaoz_nav_segment segment, float part, const khaoz_nav_stand& stand) const {
        const auto along = [&](float from, float to) { return part == 1.0F ? to : from + (to - from) * part; };
        const khaoz_nav_rest_point point{along(segment.from.x, segment.to.x), along(segment.from.z, segment.to.z),
                                         stand};
        khaoz_nav_rest rest{};
        REQUIRE(khaoz_nav_rest_heights(world_.value(), &point, 1, &rest) == KHAOZ_OK);
        return rest;
    }
    void follow(const khaoz_nav_segment& segment) {
        const std::array ends{segment.from, segment.to};
        std::array<khaoz_nav_cell, 2> cells{};
        std::array<uint8_t, 2> admitted{};
        REQUIRE(khaoz_nav_find_starts(world_.value(), ends.data(), 2, 0.0F, 0.0F, cells.data(), admitted.data()) ==
                KHAOZ_OK);
        const khaoz_nav_stand first{cells[0].x, cells[0].z, static_cast<uint32_t>(cells[0].layer)};
        ++found_.lines;
        const float length = std::hypot(segment.to.x - segment.from.x, segment.to.z - segment.from.z);
        for (const float step : {0.1F, 0.001F}) {
            auto& most = step == 0.1F ? found_.for_ten : found_.for_one;
            auto last = rest_at(segment, 0.0F, first);
            const int steps = std::max(static_cast<int>(std::ceil(length / step)), 1);
            for (int i = 1; i <= steps; ++i) {
                const float part = std::min(static_cast<float>(i) * step / std::max(length, step), 1.0F);
                const auto next = rest_at(segment, i == steps ? 1.0F : part, last.stand);
                ++found_.points;
                if (next.state != KHAOZ_NAV_REST_FOUND) {
                    ++found_.lost;
                    return;
                }
                most = std::max(most, std::abs(next.height - last.height));
                if (next.stand.x != last.stand.x || next.stand.z != last.stand.z)
                    found_.between_centres =
                        std::max(found_.between_centres, std::abs(centre(next.stand) - centre(last.stand)));
                last = next;
            }
            found_.elsewhere += static_cast<std::size_t>(last.stand.x != cells[1].x || last.stand.z != cells[1].z ||
                                                         last.stand.rank != static_cast<uint32_t>(cells[1].layer));
        }
    }
    [[nodiscard]] float centre(const khaoz_nav_stand& stand) const {
        const auto place = centres_.at(stand.x, stand.z);
        const khaoz_nav_rest_point point{place.x, place.z, stand};
        khaoz_nav_rest rest{};
        REQUIRE(khaoz_nav_rest_heights(world_.value(), &point, 1, &rest) == KHAOZ_OK);
        return rest.height;
    }

    nav_test::cut_pieces pieces_;
    nav_test::world_token world_;
    nav_test::random_questions random_;
    khaoz_worldstore_token map_;
    nav::column_centers centres_;
    walked_heights found_;
};

void report(const std::string& name, const walked_heights& found) {
    CHECK(found.lost == 0);
    CHECK(found.elsewhere == 0);
    std::cout << "ANSWERS walks " << name << " lines " << found.lines << " points " << found.points << " lost "
              << found.lost << " elsewhere " << found.elsewhere << " most_for_10_cm " << found.for_ten
              << " most_for_1_mm " << found.for_one << " most_between_centres " << found.between_centres << '\n';
}

/// Ground with height in it: a slope, flights of steps, and uneven ground whose dearer steps are walls.
std::map<std::string, nav_test::level_map> uneven_maps(unsigned seed) {
    std::map<std::string, nav_test::level_map> maps;
    std::mt19937 random(seed);
    std::uniform_real_distribution<float> bump(0.0F, 0.5F);
    for (const std::string name : {"slope", "steps", "uneven"}) {
        nav_test::level_map map(40, 40);
        for (int z = 0; z < 40; ++z)
            for (int x = 0; x < 40; ++x) {
                const int flight = x / 3;
                map.at({0, x, z}) = name == "slope"   ? 0.1F * static_cast<float>(x) - 0.05F * static_cast<float>(z)
                                    : name == "steps" ? 0.35F * static_cast<float>(flight)
                                                      : bump(random);
            }
        maps.emplace(name, map);
    }
    auto bridge = nav_test::footbridge();
    bridge.radius = 0.1;
    maps.emplace("ramp", bridge);
    return maps;
}

template <class Work> double microseconds(Work work) {
    const auto started = std::chrono::steady_clock::now();
    work();
    return std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - started).count();
}

struct pair_case {
    int metres;
    khaoz_nav_vector from, to;
};

std::vector<pair_case> read_pairs(const std::string& path) {
    std::ifstream file(path);
    std::vector<pair_case> result;
    int metres = 0;
    std::array<uint32_t, 6> bits{};
    std::array<uint64_t, 6> recorded{};
    while (file >> metres >> bits[0] >> bits[1] >> bits[2] >> bits[3] >> bits[4] >> bits[5] >> recorded[0] >>
           recorded[1] >> recorded[2] >> recorded[3] >> recorded[4] >> recorded[5]) {
        const auto at = [&](std::size_t i) { return std::bit_cast<float>(bits.at(i)); };
        result.push_back({metres, {at(0), at(1), at(2)}, {at(3), at(4), at(5)}});
    }
    return result;
}

/// Runs whole answers over a map and over its blocks in short rounds, one after the other, and keeps the smallest.
void time_answers(khaoz_worldstore_token map, nav_test::world_token& world, float radius,
                  const std::vector<pair_case>& pairs, int rounds) {
    nav_test::token dry;
    REQUIRE(khaoz_nav_map_exclude(map, 4, &dry.value) == KHAOZ_OK);
    const nav_test::search_token map_search, world_search;
    std::vector<khaoz_nav_waypoint> waypoints(8192);
    for (const int metres : {5, 30})
        for (const uint32_t areas : {0U, 4U}) {
            std::array<std::vector<khaoz_nav_question>, 2> questions;
            for (const auto& pair : pairs)
                if (pair.metres == metres)
                    for (std::size_t side = 0; side < 2; ++side) {
                        const auto view = side == 0 ? (areas == 0 ? map : dry.value) : world.view(areas);
                        auto question = nav_test::point_question(
                            view, side == 0 ? map_search.value : world_search.value, pair.from, pair.to);
                        question.radius = radius;
                        questions.at(side).push_back(question);
                    }
            std::array best{std::numeric_limits<double>::infinity(), std::numeric_limits<double>::infinity()};
            std::array<std::size_t, 2> length{};
            const auto run = [&](std::size_t side) {
                khaoz_nav_answer answer{};
                length.at(side) = 0;
                for (const auto& question : questions.at(side)) {
                    auto batch = nav_test::batch_of(&question, &answer, 1, waypoints.data(), 8192);
                    static_cast<void>(khaoz_nav_find_paths(&batch));
                    length.at(side) += answer.waypoint_count;
                }
            };
            run(0);
            run(1);
            for (int round = 0; round < rounds * 2; ++round) {
                const auto side = static_cast<std::size_t>((round / 2 + round) % 2);
                best.at(side) = std::min(best.at(side), microseconds([&] { run(side); }));
            }
            CHECK(length[0] == length[1]);
            const auto count = static_cast<double>(questions[0].size());
            std::cout << "ANSWERS time " << metres << " m areas " << areas << " whole_us " << best[0] / count
                      << " blocks_us " << best[1] / count << " change " << 100.0 * (best[1] / best[0] - 1.0) << " %\n";
        }
}

/// Two hundred creatures of a tick, each beside the stand on which it was before.
void time_heights(const nav::map& map, nav_test::world_token& world, int rounds) {
    nav_test::random_questions random(map, 5);
    std::vector<khaoz_nav_vector> feet;
    while (feet.size() < 200)
        feet.push_back(random.next().start);
    std::vector<khaoz_nav_rest> rests(200);
    std::vector<uint8_t> admitted(200);
    REQUIRE(khaoz_nav_find_rests(world.value(), feet.data(), 200, rests.data(), admitted.data()) == KHAOZ_OK);
    std::vector<khaoz_nav_rest_point> points(feet.size());
    for (std::size_t i = 0; i < feet.size(); ++i)
        points[i] = {feet[i].x + 0.06F, feet[i].z - 0.04F, rests[i].stand};
    double heights = std::numeric_limits<double>::infinity();
    double searched = heights;
    for (int round = 0; round < rounds * 20; ++round) {
        heights =
            std::min(heights, microseconds([&] {
                         static_cast<void>(khaoz_nav_rest_heights(world.value(), points.data(), 200, rests.data()));
                     }));
        searched = std::min(
            searched, microseconds([&] {
                static_cast<void>(khaoz_nav_find_rests(world.value(), feet.data(), 200, rests.data(), admitted.data()));
            }));
    }
    std::cout << "ANSWERS heights of 200 points us " << heights << " and 200 places to stand us " << searched << '\n';
}

} // namespace

TEST_SUITE("nav_answers_diagnostic") {

    TEST_CASE("walks allowed lines and says how far the height changes on the way") {
        const auto lines = environment("KHAOZ_NAV_ANSWER_WALKS");
        if (lines.empty())
            return;
        std::vector<std::filesystem::path> files;
        const auto folder = environment("KHAOZ_GROUND_CORPUS_SETS");
        for (const auto& entry : std::filesystem::directory_iterator(folder.empty() ? "." : folder))
            if (entry.path().extension() == ".kenc")
                files.push_back(entry.path());
        if (const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty())
            files.emplace_back(path);
        for (const auto& file : files) {
            auto corpus = nav_corpus::read(file);
            nav_test::token token;
            const auto input = corpus.descriptor();
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            const int width = corpus.capture.width / 2;
            height_walker walker(token.value, {{token.hold()}, {}, {}, {-width, 60}, {}}, 9);
            walker.walk(std::stoi(lines));
            report(file.stem().string(), walker.found());
        }
        for (const auto& [name, map] : uneven_maps(3)) {
            const nav_test::held_map held(map, {-20, 44});
            height_walker walker(held.token.value, held.whole, 9);
            walker.walk(std::stoi(lines) * 10);
            report(name, walker.found());
        }
    }

    TEST_CASE("measures whole answers over a map and over its blocks in turn, and heights for a tick") {
        const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL");
        const auto file = environment("KHAOZ_NAV_ROUTE_PAIRS");
        const auto rounds = environment("KHAOZ_NAV_ANSWER_ROUNDS");
        if (path.empty() || file.empty() || rounds.empty())
            return;
        auto corpus = nav_corpus::read(path);
        nav_test::token token;
        const auto input = corpus.descriptor();
        REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
        const auto column = [&](float minimum) {
            return static_cast<int>(std::lround(minimum / corpus.capture.cell_size));
        };
        const nav_test::whole_map whole{
            {token.hold()}, {}, {}, {column(corpus.capture.min_x), column(corpus.capture.min_z)}, {}};
        nav_test::world_token world(nav_test::cut_and_read(whole));
        time_answers(token.value, world, static_cast<float>(corpus.body.radius), read_pairs(file), std::stoi(rounds));
        time_heights(*whole.bodies[0]->owner, world, std::stoi(rounds));
    }

    TEST_CASE("random questions, lines and starts get the same whole answers over a map and over its blocks") {
        const auto count = environment("KHAOZ_NAV_ANSWER_QUESTIONS");
        const auto lines = environment("KHAOZ_NAV_ANSWER_SEGMENTS");
        if (count.empty() || lines.empty())
            return;
        const auto chosen = [](const char* name) {
            const auto value = environment(name);
            return value.empty() ? -1 : std::stoi(value);
        };
        const int only_cut = chosen("KHAOZ_NAV_WORLD_CUT");
        const int only_radius = chosen("KHAOZ_NAV_ANSWER_RADIUS");
        const auto folder = environment("KHAOZ_GROUND_CORPUS_SETS");
        std::vector<std::filesystem::path> files;
        if (const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty())
            files.emplace_back(path);
        else
            for (const auto& entry : std::filesystem::directory_iterator(folder.empty() ? "." : folder))
                if (entry.path().extension() == ".kenc")
                    files.push_back(entry.path());
        for (const auto& file : files) {
            auto corpus = nav_corpus::read(file);
            const auto own = corpus.body.radius;
            const double cell = corpus.capture.cell_size;
            const int width = corpus.capture.width / 2;
            const int height = corpus.capture.height / 2;
            const std::array<nav::direction, 4> cuts{{{0, 0}, {-1, -1}, {-width, 7}, {-width, -height}}};
            const std::array radii{0.0, own, 1.3 * cell};
            for (int radius = 0; radius < 3; ++radius) {
                if (only_radius >= 0 && only_radius != radius)
                    continue;
                corpus.body.radius = radii.at(static_cast<std::size_t>(radius));
                nav_test::token token;
                const auto input = corpus.descriptor();
                REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
                for (int cut = 0; cut < 4; ++cut) {
                    if (only_cut >= 0 && only_cut != cut)
                        continue;
                    const auto first = cuts.at(static_cast<std::size_t>(cut));
                    const auto found =
                        ask_random(token.value, {{token.hold()}, {}, {}, first, {}},
                                   {static_cast<unsigned>(cut * 3 + radius) + 71, std::stoi(count), std::stoi(lines)});
                    CHECK(found.differing == 0);
                    CHECK(found.segments_differing == 0);
                    CHECK(found.starts_differing == 0);
                    std::cout << "ANSWERS " << file.stem().string() << " cut " << cut << " radius " << radius
                              << " asked " << found.asked << " complete " << found.complete << " partial "
                              << found.partial << " unreachable " << found.unreachable << " refused " << found.refused
                              << " straightened " << found.straightened << " differing " << found.differing << " tied "
                              << found.tied << " expanded_differs " << found.expanded << " certified_differs "
                              << found.certified << " lines " << found.segments << " allowed " << found.allowed
                              << " differing " << found.segments_differing << " starts " << found.starts
                              << " differing " << found.starts_differing << " tied " << found.starts_tied << '\n';
                }
            }
        }
    }
}
