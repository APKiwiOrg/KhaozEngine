#include "environment.hpp"
#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "nav_level_judge.hpp"
#include "nav_random_questions.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cmath>
#include <filesystem>
#include <iostream>
#include <map>
#include <optional>
#include <random>
#include <string>

namespace {

namespace nav = nav_test::nav;

struct route_step {
    float x, z;
    int32_t layer;
    uint32_t kind;
    khaoz_nav_waypoint_stand way;
};

struct walked_route {
    khaoz_nav_vector start;
    std::vector<route_step> steps;
};

/// Where a body walks and the stand that carries it, which is the truth about its level. In the air there is none.
struct walker_state {
    khaoz_nav_vector feet;
    khaoz_nav_stand stand;
    std::optional<int32_t> layer;
};

struct level_counts {
    std::size_t rows{}, used{}, differ{}, used_differ{}, by_band{}, today_wrong{}, new_wrong{}, lacking{};
    std::map<std::string, std::size_t> kinds;
};

/// Walks bodies along routes, some of them swaying to the side, and asks on every tick for the level of their leg.
class level_walker {
  public:
    static constexpr float accept = 0.6F;
    static constexpr float tick_length = 0.1F;

    level_walker(khaoz_worldstore_token map, const nav_test::whole_map& whole, unsigned seed)
        : pieces_(nav_test::cut_and_read(whole)), world_(pieces_), judge_(map, whole, pieces_),
          cells_(whole, nav_test::load(pieces_)), first_(whole.first), random_(*whole.bodies[0]->owner, seed),
          sway_(seed) {}

    void walk_recorded(const nav_corpus::path_question& path) {
        walked_route route{path.request.start, {}};
        for (const auto& [x, z, layer, kind] : path.answer.final_route) {
            const float at_x = std::bit_cast<float>(x);
            const float at_z = std::bit_cast<float>(z);
            const auto cell = map().layers[static_cast<std::size_t>(layer)].cell_of(at_x, at_z);
            REQUIRE(cell.has_value());
            const auto [rank, column_x, column_z] = cells_.in_world({layer, cell->x, cell->z});
            const bool leaves =
                kind != KHAOZ_NAV_WAYPOINT_WALK || (!route.steps.empty() && route.steps.back().layer != layer);
            route.steps.push_back(
                {at_x, at_z, layer, kind, {{column_x, column_z, static_cast<uint32_t>(rank)}, leaves ? 1U : 0U}});
        }
        walk(route);
    }
    void walk_random() {
        auto request = random_.next();
        request.cell_limit = 100'000;
        CHECK_FALSE(judge_.compare({request, 0, true, 0}).answer);
        const auto& [answer, waypoints, stands] = judge_.blocks();
        walked_route route{request.start, {}};
        for (std::size_t i = 0; i < waypoints.size(); ++i) {
            const auto& whole = judge_.whole().route[i];
            const bool leaves = i > 0 && judge_.whole().route[i - 1].layer != whole.layer;
            CHECK((stands[i].new_level != 0) == (leaves || whole.kind != KHAOZ_NAV_WAYPOINT_WALK));
            route.steps.push_back({whole.x, whole.z, whole.layer, whole.kind, stands[i]});
        }
        walk(route);
    }
    [[nodiscard]] const level_counts& counts() const noexcept { return counts_; }
    [[nodiscard]] std::vector<khaoz_nav_leg_body>& near_bodies() noexcept { return near_; }
    [[nodiscard]] khaoz_worldstore_token world() const noexcept { return world_.value(); }

  private:
    [[nodiscard]] const nav::map& map() const noexcept { return judge_.map(); }

    void walk(const walked_route& route) {
        if (route.steps.empty())
            return;
        for (const float aside : {0.0F, 0.25F, accept})
            walk(route, aside);
    }

    void walk(const walked_route& route, float aside) {
        khaoz_nav_stand under{};
        khaoz_nav_world_verdict found{};
        REQUIRE(khaoz_nav_world_stands_under(world(), &route.start, 1, &under, &found) == KHAOZ_OK);
        if (found.verdict != KHAOZ_NAV_VERDICT_YES)
            return;
        walker_state body{route.start, under, nav_test::layer_at(map(), route.start).layer};
        float side = 0.0F;
        std::size_t index = 0;
        std::uniform_real_distribution<float> pull(-0.15F, 0.15F);
        for (int tick = 0; tick < 20'000 && index < route.steps.size(); ++tick) {
            side = std::clamp(side + pull(sway_), -aside, aside);
            const auto& target = route.steps[index];
            const auto feet = beside(body.feet, target, side);
            while (index < route.steps.size() && consumed(route, index, feet, body.layer))
                ++index;
            if (index < route.steps.size() && !step(route, index, body))
                return;
        }
    }

    [[nodiscard]] static khaoz_nav_vector beside(khaoz_nav_vector feet, const route_step& target, float side) {
        const float dx = target.x - feet.x;
        const float dz = target.z - feet.z;
        const float length = std::hypot(dx, dz);
        return length < 0.01F ? feet
                              : khaoz_nav_vector{feet.x - dz / length * side, feet.y, feet.z + dx / length * side};
    }

    /// Asks for the active waypoint as a follower does, and says whether today's answer consumes it.
    [[nodiscard]] bool consumed(const walked_route& route, std::size_t index, khaoz_nav_vector feet,
                                std::optional<int32_t> truth) {
        const auto& target = route.steps[index];
        // A mover asks about a drop only once the body is in the column where it lands.
        if (target.kind == KHAOZ_NAV_WAYPOINT_DROP && !same_column(target, feet))
            return false;
        const bool used = std::hypot(target.x - feet.x, target.z - feet.z) <= accept;
        const auto today = nav_test::layer_at(map(), feet);
        const bool on = today.layer == target.layer;
        const khaoz_nav_leg_body asked{index == 0 ? khaoz_nav_stand{0, 0, KHAOZ_NAV_NO_RANK}
                                                  : route.steps[index - 1].way.stand,
                                       route.start.x, route.start.z, target.way, feet};
        khaoz_nav_world_verdict verdict{};
        REQUIRE(khaoz_nav_world_check_levels(world(), &asked, 1, &verdict) == KHAOZ_OK);
        const bool now = verdict.verdict == KHAOZ_NAV_VERDICT_YES;
        const bool real = truth ? *truth == target.layer : on;
        ++counts_.rows;
        counts_.used += static_cast<std::size_t>(used);
        counts_.by_band += static_cast<std::size_t>(today.by_band);
        counts_.lacking += static_cast<std::size_t>(verdict.verdict == KHAOZ_NAV_VERDICT_BLOCK);
        counts_.today_wrong += static_cast<std::size_t>(on != real);
        counts_.new_wrong += static_cast<std::size_t>(now != real);
        if (used && near_.size() < 200'000)
            near_.push_back(asked);
        if (on != now) {
            ++counts_.differ;
            counts_.used_differ += static_cast<std::size_t>(used);
            ++counts_.kinds[std::string(on ? "today yes" : "today no") +
                            (!truth ? ", in the air"
                             : real ? ", is on it"
                                    : ", is not") +
                            (today.by_band ? ", by band" : ", by surface") + (used ? ", near" : ", far")];
        }
        if (now != real && ++shown_ <= 6)
            std::cout << "LEVELS new wrong at " << feet.x << ' ' << feet.y << ' ' << feet.z << " to " << target.x << ' '
                      << target.z << " layer " << target.layer << " body on " << truth.value_or(-1) << " today " << on
                      << " kind " << target.kind << " new level " << target.way.new_level << " index " << index << '\n';
        return used && real;
    }

    [[nodiscard]] bool same_column(const route_step& target, khaoz_nav_vector feet) const {
        const auto& level = map().layers[static_cast<std::size_t>(target.layer)];
        const auto at = level.cell_of(feet.x, feet.z);
        const auto landing = level.cell_of(target.x, target.z);
        return at && landing && at->x == landing->x && at->z == landing->z;
    }
    [[nodiscard]] float height_of(const route_step& target) const {
        const auto& level = map().layers[static_cast<std::size_t>(target.layer)];
        const auto cell = level.cell_of(target.x, target.z);
        REQUIRE(cell.has_value());
        return level.feet(cell->x, cell->z).y;
    }

    /// Moves the body one tick on, over the ground or through the air to a landing.
    [[nodiscard]] bool step(const walked_route& route, std::size_t index, walker_state& body) {
        const auto& target = route.steps[index];
        const float dx = target.x - body.feet.x;
        const float dz = target.z - body.feet.z;
        const float length = std::hypot(dx, dz);
        const float part = length <= tick_length ? 1.0F : tick_length / length;
        const nav::ground_point next{body.feet.x + dx * part, body.feet.z + dz * part};
        if (target.kind != KHAOZ_NAV_WAYPOINT_WALK) {
            body.feet = {next.x, body.feet.y + (height_of(target) - body.feet.y) * part, next.z};
            body.layer.reset();
            if (part == 1.0F)
                arrive(target, body);
            return true;
        }
        const khaoz_nav_rest_point point{next.x, next.z, body.stand};
        khaoz_nav_rest rest{};
        REQUIRE(khaoz_nav_rest_heights(world(), &point, 1, &rest) == KHAOZ_OK);
        // A stair to another level is climbed where the column also has a step on the old one.
        if (part == 1.0F && target.way.new_level != 0) {
            arrive(target, body);
            return true;
        }
        if (rest.state != KHAOZ_NAV_REST_FOUND)
            return false;
        body.feet = {next.x, rest.height, next.z};
        body.stand = rest.stand;
        body.layer = layer_of(rest.stand);
        return true;
    }
    void arrive(const route_step& target, walker_state& body) const {
        body.feet = {target.x, height_of(target), target.z};
        body.stand = target.way.stand;
        body.layer = target.layer;
    }
    [[nodiscard]] int32_t layer_of(khaoz_nav_stand stand) const {
        for (std::size_t i = 0; i < map().layers.size(); ++i) {
            const nav::node cell{static_cast<int32_t>(i), stand.x - first_.x, stand.z - first_.z};
            if (map().cell(cell).accepted && cells_.in_world(cell).layer == static_cast<int32_t>(stand.rank))
                return cell.layer;
        }
        return -1;
    }

    nav_test::cut_pieces pieces_;
    nav_test::world_token world_;
    nav_test::answer_judge judge_;
    nav_test::world_judge cells_;
    nav::direction first_;
    nav_test::random_questions random_;
    std::mt19937 sway_;
    level_counts counts_;
    std::vector<khaoz_nav_leg_body> near_;
    int shown_{};
};

template <class Work> double smallest(int rounds, Work work) {
    double best = std::numeric_limits<double>::infinity();
    for (int i = 0; i < rounds; ++i) {
        const auto begin = std::chrono::steady_clock::now();
        work();
        best =
            std::min(best, std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - begin).count());
    }
    return best;
}

/// Today's comparison and the calls for one body and for 200, each on bodies spread over the walks.
void time_calls(const nav::map& map, khaoz_worldstore_token world, const std::vector<khaoz_nav_leg_body>& bodies,
                int rounds) {
    constexpr std::size_t crowd = 200;
    if (bodies.size() < crowd)
        return;
    std::vector<khaoz_nav_leg_body> some;
    for (std::size_t i = 0; i < crowd; ++i)
        some.push_back(bodies[i * (bodies.size() / crowd)]);
    std::vector<khaoz_nav_vector> feet;
    for (const auto& body : some)
        feet.push_back(body.feet);
    std::vector<khaoz_nav_world_verdict> verdicts(crowd);
    std::vector<khaoz_nav_stand> stands(crowd);
    int64_t sum = 0;
    const auto today = smallest(rounds, [&] {
        for (const auto& body : some)
            sum += nav_test::layer_at(map, body.feet).layer;
    });
    const auto together = smallest(
        rounds, [&] { static_cast<void>(khaoz_nav_world_check_levels(world, some.data(), crowd, verdicts.data())); });
    const auto apart = smallest(rounds, [&] {
        for (std::size_t i = 0; i < crowd; ++i)
            static_cast<void>(khaoz_nav_world_check_levels(world, &some[i], 1, &verdicts[i]));
    });
    const auto one = smallest(
        rounds, [&] { static_cast<void>(khaoz_nav_world_check_levels(world, some.data(), 1, verdicts.data())); });
    const auto under = smallest(rounds, [&] {
        static_cast<void>(khaoz_nav_world_stands_under(world, feet.data(), crowd, stands.data(), verdicts.data()));
    });
    std::cout << "LEVELS microseconds one " << one << " 200 in one call " << together << " 200 calls " << apart
              << " stands under 200 " << under << " whole map rule 200 " << today << " sum " << sum << '\n';
}

} // namespace

TEST_SUITE("nav_world_levels_diagnostic") {

    TEST_CASE("bodies walk recorded and random routes and are asked on every tick for the level of their leg") {
        const auto count = khaoz::test::env_value("KHAOZ_NAV_LEVEL_WALKS");
        if (count.empty())
            return;
        const auto rounds = khaoz::test::env_value("KHAOZ_NAV_LEVEL_ROUNDS");
        std::vector<std::filesystem::path> files;
        if (const auto path = khaoz::test::env_value("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty())
            files.emplace_back(path);
        else
            for (const auto& entry : std::filesystem::directory_iterator("."))
                if (entry.path().extension() == ".kenc")
                    files.push_back(entry.path());
        std::ranges::sort(files);
        for (const auto& file : files) {
            auto corpus = nav_corpus::read(file);
            nav_test::token token;
            const auto input = corpus.descriptor();
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            const nav_test::whole_map whole{{token.hold()}, {}, {}, {-corpus.capture.width / 2, 7}, {}};
            level_walker walker(token.value, whole, 17);
            for (const auto& path : corpus.paths)
                walker.walk_recorded(path);
            for (int i = 0; i < std::stoi(count); ++i)
                walker.walk_random();
            const auto& found = walker.counts();
            CHECK(found.lacking == 0);
            std::cout << "LEVELS " << file.stem().string() << " rows " << found.rows << " near " << found.used
                      << " differ " << found.differ << " near and differ " << found.used_differ << " by band "
                      << found.by_band << " today wrong " << found.today_wrong << " new wrong " << found.new_wrong
                      << '\n';
            for (const auto& [kind, times] : found.kinds)
                std::cout << "LEVELS   " << kind << ": " << times << '\n';
            if (!rounds.empty())
                time_calls(*whole.bodies[0]->owner, walker.world(), walker.near_bodies(), std::stoi(rounds));
        }
    }
}
