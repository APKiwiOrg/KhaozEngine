#include "environment.hpp"
#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "nav_level_judge.hpp"
#include "nav_level_lateness.hpp"
#include "nav_random_questions.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cmath>
#include <filesystem>
#include <iostream>
#include <limits>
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
    std::size_t rows{}, used{}, upper{}, upper_used{}, differ{}, used_differ{}, by_band{}, today_wrong{}, new_wrong{},
        lacking{};
    std::size_t unsure{}, unsure_used{};
    std::size_t in_air{}, in_ledge{}; ///< Wrong answers where no body stands: on a link, or in the ground.
    std::map<std::string, std::size_t> kinds;
};

/// The leg to a waypoint of a route, with the way that begins at the start for the first one.
khaoz_nav_leg_body on_leg(const walked_route& route, std::size_t index, khaoz_nav_vector feet) {
    return {index == 0 ? khaoz_nav_stand{0, 0, KHAOZ_NAV_NO_RANK} : route.steps[index - 1].way.stand,
            route.start.x,
            route.start.z,
            route.steps[index].way,
            feet,
            0,
            {}};
}

/// Puts a body on every surface beside a waypoint, also where it may not stand, and asks for the leg from there.
class side_probe {
  public:
    /// Farther apart than this in height, two surfaces that near each other are not one floor.
    static constexpr float apart = 1.5F;

    void ask(const nav::map& map, khaoz_worldstore_token world, const walked_route& route, float reach) {
        std::vector<khaoz_nav_leg_body> bodies;
        for (std::size_t i = 0; i < route.steps.size(); ++i) {
            const auto& way = route.steps[i];
            const auto& level = map.layers[static_cast<std::size_t>(way.layer)];
            const auto cell = level.cell_of(way.x, way.z);
            if (!cell)
                continue;
            const float height = level.feet(cell->x, cell->z).y;
            const float size = level.grid.cell_size;
            const int cells = static_cast<int>(reach / size);
            for (int dz = -cells; dz <= cells; ++dz)
                for (int dx = -cells; dx <= cells; ++dx) {
                    const nav::ground_point beside{static_cast<float>(dx) * size, static_cast<float>(dz) * size};
                    if (std::hypot(beside.x, beside.z) > reach)
                        continue;
                    for (const auto& surface : map.columns.column(cell->x + dx, cell->z + dz)) {
                        if (surface.headroom < static_cast<float>(map.body.height))
                            continue;
                        ++places;
                        if (std::abs(surface.height - height) <= apart)
                            continue;
                        bodies.push_back(on_leg(route, i, {way.x + beside.x, surface.height, way.z + beside.z}));
                        stands_.push_back(std::ranges::any_of(map.layers, [&](const nav::layer& other) {
                            const auto there = other.cell(cell->x + dx, cell->z + dz);
                            return there.accepted && there.surface == surface.height;
                        }));
                    }
                }
            count(world, map, way.layer, bodies, height);
            bodies.clear();
            stands_.clear();
        }
    }

    std::size_t places{}, far{}, today_yes{}, new_yes{}, new_over{}, on_stand{}, only_new{};

  private:
    std::vector<bool> stands_; ///< Whether each surface that is asked for carries a body.

    void count(khaoz_worldstore_token world, const nav::map& map, int32_t layer,
               const std::vector<khaoz_nav_leg_body>& bodies, float height) {
        std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
        REQUIRE(khaoz_nav_world_check_levels(world, bodies.data(), static_cast<uint32_t>(bodies.size()),
                                             verdicts.data()) == KHAOZ_OK);
        far += bodies.size();
        for (std::size_t i = 0; i < bodies.size(); ++i) {
            const bool today = nav_test::layer_at(map, bodies[i].feet).layer == layer;
            const bool now = verdicts[i].verdict == KHAOZ_NAV_VERDICT_YES;
            today_yes += static_cast<std::size_t>(today);
            new_yes += static_cast<std::size_t>(now);
            new_over += static_cast<std::size_t>(now && bodies[i].feet.y > height);
            on_stand += static_cast<std::size_t>(now && stands_[i]);
            only_new += static_cast<std::size_t>(now && !today);
        }
    }
};

/// Walks bodies along routes, some of them swaying to the side, and asks on every tick for the level of their leg. A
/// waypoint is taken when the answer is yes, as a follower does it.
class level_walker {
  public:
    static constexpr float accept = 0.6F;
    static constexpr float tick_length = 0.1F;
    /// A body that gets no yes for so many ticks at a waypoint, and comes no nearer to it, stays there.
    static constexpr std::size_t patience = 20;

    level_walker(khaoz_worldstore_token token, const nav_test::whole_map& whole, unsigned seed)
        : pieces_(nav_test::cut_and_read(whole)), world_(pieces_), judge_(token, whole, pieces_),
          cells_(whole, nav_test::load(pieces_)), first_(whole.first), random_(*whole.bodies[0]->owner, seed),
          sway_(seed), radius_(static_cast<float>(whole.bodies[0]->owner->body.radius)) {
        const auto& layers = map().layers;
        for (std::size_t layer = 1; layer < layers.size(); ++layer)
            for (int z = 0; z < layers[layer].grid.height; ++z)
                for (int x = 0; x < layers[layer].grid.width; ++x)
                    if (layers[layer].cell(x, z).accepted)
                        upper_.push_back({static_cast<int32_t>(layer), x, z});
    }

    void walk_recorded(const nav_corpus::path_question& path) {
        name_ = "recorded " + std::to_string(++recorded_);
        walked_route route{path.request.start, {}};
        for (const auto& [x, z, layer, kind] : path.answer.final_route) {
            const float at_x = std::bit_cast<float>(x);
            const float at_z = std::bit_cast<float>(z);
            const auto cell = map().layers[static_cast<std::size_t>(layer)].cell_of(at_x, at_z);
            REQUIRE(cell.has_value());
            if (!cell)
                return;
            const auto [rank, column_x, column_z] = cells_.in_world({layer, cell->x, cell->z});
            const bool leaves =
                kind != KHAOZ_NAV_WAYPOINT_WALK || (!route.steps.empty() && route.steps.back().layer != layer);
            route.steps.push_back(
                {at_x, at_z, layer, kind, {{column_x, column_z, static_cast<uint32_t>(rank)}, leaves ? 1U : 0U}});
        }
        walk(route);
    }
    void walk_random() {
        name_ = "random " + std::to_string(++tried_);
        walk_asked(random_.next());
    }
    /// Walks between a stand above the lowest layer and one of any layer close to it, one time up and one time down.
    void walk_upper() {
        name_ = "upper " + std::to_string(++upper_tried_);
        const auto any = [&](int low, int high) { return std::uniform_int_distribution<int>(low, high)(sway_); };
        for (int tries = 0; tries < 1000 && !upper_.empty(); ++tries) {
            const auto high = upper_[static_cast<std::size_t>(any(0, static_cast<int>(upper_.size()) - 1))];
            const nav::node other{any(0, static_cast<int>(map().layers.size()) - 1), high.x + any(-40, 40),
                                  high.z + any(-40, 40)};
            if (!map().layers.front().contains(other.x, other.z) || !map().cell(other).accepted)
                continue;
            nav::search_request request{};
            request.start = feet_of(upper_tried_ % 2 == 0 ? other : high);
            request.goal.anchor = feet_of(upper_tried_ % 2 == 0 ? high : other);
            walk_asked(request);
            return;
        }
    }
    [[nodiscard]] const std::array<level_counts, 2>& counts() const noexcept { return counts_; }
    [[nodiscard]] nav_test::level_lateness& lateness() noexcept { return lateness_; }
    [[nodiscard]] const side_probe& side() const noexcept { return side_; }
    [[nodiscard]] std::vector<khaoz_nav_leg_body>& near_bodies() noexcept { return near_; }
    [[nodiscard]] khaoz_worldstore_token world() const noexcept { return world_.value(); }

  private:
    [[nodiscard]] const nav::map& map() const noexcept { return judge_.map(); }
    [[nodiscard]] khaoz_nav_vector feet_of(nav::node stand) const {
        return map().layers[static_cast<std::size_t>(stand.layer)].feet(stand.x, stand.z);
    }

    void walk_asked(nav::search_request request) {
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

    void walk(const walked_route& route) {
        if (route.steps.empty())
            return;
        side_.ask(map(), world(), route, accept);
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
        std::size_t index = 0, waited = 0;
        std::uniform_real_distribution<float> pull(-0.15F, 0.15F);
        for (int tick = 0; tick < 20'000 && index < route.steps.size(); ++tick) {
            side = std::clamp(side + pull(sway_), -aside, aside);
            const auto& target = route.steps[index];
            const auto [feet, carrier] = pushed(body, target, side);
            auto next = tick_answer::on;
            for (; index < route.steps.size(); ++index, waited = 0) {
                next = consumed(route, index, feet, carrier, std::abs(side) > radius_);
                if (next != tick_answer::taken)
                    break;
                lateness_.take(waited);
            }
            waited += static_cast<std::size_t>(next == tick_answer::waits);
            if (waited > patience + static_cast<std::size_t>(2.0F * accept / tick_length)) {
                ++lateness_.staying;
                std::cout << "LEVELS   stays, " << name_ << " waypoint " << index << " feet " << feet.x << ' ' << feet.y
                          << ' ' << feet.z << '\n';
                return;
            }
            if (index < route.steps.size() && !step(route, index, body))
                return;
        }
    }

    struct pushed_body {
        khaoz_nav_vector feet;
        std::optional<int32_t> layer;
    };

    /// Pushes a body to the side. It rests wherever stands lead on, and keeps its last height beyond them.
    [[nodiscard]] pushed_body pushed(const walker_state& body, const route_step& target, float side) const {
        const float dx = target.x - body.feet.x;
        const float dz = target.z - body.feet.z;
        const float length = std::hypot(dx, dz);
        pushed_body now{body.feet, body.layer};
        if (length < 0.01F)
            return now;
        const float reach = map().layers.front().grid.cell_size * 0.5F;
        const int parts = static_cast<int>(std::ceil(std::abs(side) / reach));
        auto stand = body.stand;
        bool rests = body.layer.has_value();
        for (int part = 1; part <= parts; ++part) {
            const float aside = side * static_cast<float>(part) / static_cast<float>(parts);
            now.feet.x = body.feet.x - dz / length * aside;
            now.feet.z = body.feet.z + dx / length * aside;
            const khaoz_nav_rest_point point{now.feet.x, now.feet.z, stand};
            khaoz_nav_rest rest{};
            REQUIRE(khaoz_nav_rest_heights(world(), &point, 1, &rest) == KHAOZ_OK);
            rests &= rest.state == KHAOZ_NAV_REST_FOUND;
            if (rests) {
                now = {{point.x, rest.height, point.z}, layer_of(rest.stand)};
                stand = rest.stand;
            }
        }
        if (!rests && now.layer)
            now.layer = carrier_of(now.feet).value_or(*now.layer);
        return now;
    }

    /// What a body does about its active waypoint: goes on to it, waits beside it on its level for a yes, or takes it.
    enum class tick_answer : uint8_t { on, waits, taken };

    [[nodiscard]] tick_answer consumed(const walked_route& route, std::size_t index, khaoz_nav_vector feet,
                                       std::optional<int32_t> truth, bool far_aside) {
        auto& counts = counts_.at(far_aside ? 1 : 0);
        const auto& target = route.steps[index];
        // A mover asks about a drop only once the body is in the column where it lands.
        if (target.kind == KHAOZ_NAV_WAYPOINT_DROP && !same_column(target, feet))
            return tick_answer::on;
        const bool used = std::hypot(target.x - feet.x, target.z - feet.z) <= accept;
        const auto today = nav_test::layer_at(map(), feet);
        const bool on = today.layer == target.layer;
        const auto asked = on_leg(route, index, feet);
        khaoz_nav_world_verdict verdict{};
        REQUIRE(khaoz_nav_world_check_levels(world(), &asked, 1, &verdict) == KHAOZ_OK);
        const bool now = verdict.verdict == KHAOZ_NAV_VERDICT_YES;
        const bool unsure = verdict.verdict == KHAOZ_NAV_VERDICT_UNSURE;
        const bool real = truth ? *truth == target.layer : on;
        const bool wrong = !unsure && now != real;
        const bool stands = truth && !in_ground(feet);
        ++counts.rows;
        counts.used += static_cast<std::size_t>(used);
        counts.upper += static_cast<std::size_t>(target.layer > 0);
        counts.upper_used += static_cast<std::size_t>(used && target.layer > 0);
        counts.by_band += static_cast<std::size_t>(today.by_band);
        counts.lacking += static_cast<std::size_t>(verdict.verdict == KHAOZ_NAV_VERDICT_BLOCK);
        counts.today_wrong += static_cast<std::size_t>(on != real);
        counts.unsure += static_cast<std::size_t>(unsure);
        counts.unsure_used += static_cast<std::size_t>(unsure && used);
        counts.new_wrong += static_cast<std::size_t>(wrong && stands);
        counts.in_air += static_cast<std::size_t>(wrong && !truth);
        counts.in_ledge += static_cast<std::size_t>(wrong && truth && !stands);
        if (used && near_.size() < 200'000)
            near_.push_back(asked);
        if (!unsure && on != now) {
            ++counts.differ;
            counts.used_differ += static_cast<std::size_t>(used);
            ++counts.kinds[std::string(on ? "today yes" : "today no") +
                           (!truth ? ", in the air"
                            : real ? ", is on it"
                                   : ", is not") +
                           (today.by_band ? ", by band" : ", by surface") + (used ? ", near" : ", far")];
        }
        if (wrong || (!unsure && on != now)) {
            const auto begin = index == 0 ? nav::ground_point{route.start.x, route.start.z}
                                          : nav::ground_point{route.steps[index - 1].x, route.steps[index - 1].z};
            std::cout << "LEVELS   "
                      << (!wrong   ? ""
                          : stands ? "new wrong, "
                          : truth  ? "in the ground, "
                                   : "in the air, ")
                      << name_ << (far_aside ? " farther" : "") << " waypoint " << index << (used ? " near" : " far")
                      << " feet " << feet.x << ' ' << feet.y << ' ' << feet.z << " from " << begin.x << ' ' << begin.z
                      << " to " << target.x << ' ' << target.z << " layer " << target.layer << " body on "
                      << truth.value_or(-1) << " today " << on << " new " << now << '\n';
        }
        // A wrong yes is counted and not followed, because the body would leave its route.
        if (!used || !real)
            return tick_answer::on;
        return now ? tick_answer::taken : tick_answer::waits;
    }

    /// The layer whose stand lies at the height of the feet. Sway can take them across a border of layers.
    [[nodiscard]] std::optional<int32_t> carrier_of(khaoz_nav_vector feet) const {
        const auto& layers = map().layers;
        for (std::size_t i = 0; i < layers.size(); ++i)
            if (const auto at = layers[i].cell_of(feet.x, feet.z);
                at && layers[i].cell(at->x, at->z).accepted &&
                std::abs(layers[i].feet(at->x, at->z).y - feet.y) < 0.05F)
                return static_cast<int32_t>(i);
        return std::nullopt;
    }
    /// Whether the way aside leads into a ledge or a wall, where the feet keep the height of the way but no body fits.
    [[nodiscard]] bool in_ground(khaoz_nav_vector feet) const {
        const auto at = map().layers.front().cell_of(feet.x, feet.z);
        return at && std::ranges::any_of(map().columns.column(at->x, at->z), [&](const auto& surface) {
                   const double over = static_cast<double>(surface.height) - feet.y;
                   return over > map().body.step && over < map().body.height;
               });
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
        return cell ? level.feet(cell->x, cell->z).y : std::numeric_limits<float>::quiet_NaN();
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
    std::array<level_counts, 2> counts_; ///< Feet within the body's radius of their way, and feet farther off.
    nav_test::level_lateness lateness_;
    side_probe side_;
    std::vector<khaoz_nav_leg_body> near_;
    float radius_;
    std::string name_;
    std::vector<nav::node> upper_;
    int recorded_{}, tried_{}, upper_tried_{};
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
    some.reserve(crowd);
    for (std::size_t i = 0; i < crowd; ++i)
        some.push_back(bodies[i * (bodies.size() / crowd)]);
    std::vector<khaoz_nav_vector> feet;
    feet.reserve(crowd);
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
        nav_test::level_lateness lateness;
        for (const auto& file : files) {
            auto corpus = nav_corpus::read(file);
            nav_test::token token;
            const auto input = corpus.descriptor();
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            const nav_test::whole_map whole{{token.hold()}, {}, {}, {-corpus.capture.width / 2, 7}, {}};
            level_walker walker(token.value, whole, 17);
            for (const auto& path : corpus.paths)
                walker.walk_recorded(path);
            for (int i = 0; i < std::stoi(count); ++i) {
                walker.walk_random();
                walker.walk_upper();
            }
            const auto& [within, farther] = walker.counts();
            for (const auto* counts : {&within, &farther}) {
                const auto& found = *counts;
                CHECK(found.lacking == 0);
                CHECK(found.new_wrong == 0);
                std::cout << "LEVELS " << file.stem().string()
                          << (counts == &within ? " within the radius" : " farther") << " rows " << found.rows
                          << " near " << found.used << " to an upper layer " << found.upper << " near "
                          << found.upper_used << " differ " << found.differ << " near and differ " << found.used_differ
                          << " by band " << found.by_band << " today wrong " << found.today_wrong << " new wrong "
                          << found.new_wrong << " unsure " << found.unsure << " near and unsure " << found.unsure_used
                          << " in the air " << found.in_air << " in the ground " << found.in_ledge << '\n';
                for (const auto& [kind, times] : found.kinds)
                    std::cout << "LEVELS   " << kind << ": " << times << '\n';
            }
            lateness.add(walker.lateness());
            const auto& side = walker.side();
            CHECK(side.only_new == 0);
            CHECK(side.new_over == side.new_yes);
            CHECK(side.on_stand == 0);
            std::cout << "LEVELS " << file.stem().string() << " beside the waypoints places " << side.places
                      << " on another floor " << side.far << " today yes " << side.today_yes << " new yes "
                      << side.new_yes << " with the feet over it " << side.new_over << " on a stand " << side.on_stand
                      << " only new " << side.only_new << '\n';
            if (!rounds.empty())
                time_calls(*whole.bodies[0]->owner, walker.world(), walker.near_bodies(), std::stoi(rounds));
        }
        lateness.check("walks");
    }
}
