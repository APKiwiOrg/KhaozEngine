#include "nav_corpus_reader.hpp"
#include "nav_world_judge.hpp"
#include "worlddata/nav/exclusions.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iostream>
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

struct loaded_map {
    nav_corpus::corpus corpus;
    nav_test::token token;

    explicit loaded_map(const std::filesystem::path& file) : corpus(nav_corpus::read(file)) {
        const auto input = corpus.descriptor();
        REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
    }
    [[nodiscard]] nav_test::whole_map at(nav::direction first) const { return {{token.hold()}, {}, {}, first, {}}; }
    /// The column of the world's lattice under the first one of the map.
    [[nodiscard]] nav::direction own_place() const {
        const auto column = [&](float minimum) {
            return static_cast<int>(std::lround(minimum / corpus.capture.cell_size));
        };
        return {column(corpus.capture.min_x), column(corpus.capture.min_z)};
    }
};

/// Questions of every kind around the stands of a map, with some points beside them, outside it or between two levels.
class random_questions {
  public:
    random_questions(const nav::map& map, unsigned seed) : map_(map), random_(seed) {
        for (std::size_t layer = 0; layer < map.layers.size(); ++layer) {
            const auto& grid = map.layers[layer].grid;
            for (int z = 0; z < grid.height; ++z)
                for (int x = 0; x < grid.width; ++x)
                    if (map.layers[layer].cell(x, z).accepted)
                        stands_.push_back({static_cast<int32_t>(layer), x, z});
        }
    }

    [[nodiscard]] bool empty() const { return stands_.empty(); }
    [[nodiscard]] uint32_t areas() {
        if (number(0, 1) == 0)
            return 0;
        // A bit that no surface has still refuses where a footprint finds nothing.
        const auto some = static_cast<uint32_t>(random_()) & map_.known_areas;
        return number(0, 5) == 0 || some == 0 ? some | 1U << 31U : some;
    }
    [[nodiscard]] uint64_t quota() { return std::array<uint64_t, 6>{0, 0, 1, 7, 193, 5000}.at(pick(6)); }

    [[nodiscard]] nav::search_request next() {
        nav::search_request request{};
        const auto from = stands_[pick(stands_.size())];
        request.start = point(from);
        request.walk_only = number(0, 4) == 0;
        request.cell_limit = std::array<uint32_t, 8>{1, 2, 5, 20, 100, 1000, 4096, 100'000}.at(pick(8));
        const auto to = number(0, 2) == 0 ? stands_[pick(stands_.size())] : near(from);
        auto& goal = request.goal;
        const int kind = number(0, 9);
        if (kind < 4) {
            goal.anchor = point(to);
            return request;
        }
        const float cell = map_.layers[0].grid.cell_size;
        goal.anchor = feet(to);
        goal.target = point(to);
        goal.extent = static_cast<float>(number(0, 14)) * cell;
        goal.range = static_cast<float>(number(0, 40)) * 0.25F * cell;
        goal.body_radius = std::max(static_cast<float>(map_.body.radius), 0.1F);
        goal.body_half_height = std::max(static_cast<float>(map_.body.height) * 0.5F, goal.body_radius);
        goal.target_radius = 0.4F;
        goal.target_half_height = 0.9F;
        goal.half_extents = {0.8F, 0.5F, 0.3F};
        const double yaw = number(0, 62) * 0.1;
        goal.yaw_cosine = std::cos(yaw);
        goal.yaw_sine = std::sin(yaw);
        if (kind < 8) {
            goal.kind =
                std::array{nav::goal_kind::capsule, nav::goal_kind::box, nav::goal_kind::reach_point}.at(pick(3));
            return request;
        }
        goal.kind = nav::goal_kind::cells;
        cells_.clear();
        for (int i = number(0, 12); i >= 0; --i)
            if (const auto next = near(to); std::ranges::find(cells_, next) == cells_.end() || number(0, 9) == 0)
                cells_.push_back(next);
        goal.cells = cells_;
        return request;
    }

  private:
    int number(int low, int high) { return low + static_cast<int>(random_() % static_cast<unsigned>(high - low + 1)); }
    std::size_t pick(std::size_t count) { return random_() % count; }
    [[nodiscard]] khaoz_nav_vector feet(nav::node cell) const {
        return map_.layers[static_cast<std::size_t>(cell.layer)].feet(cell.x, cell.z);
    }
    /// One of the stands within forty cells that a few tries find, on any level.
    nav::node near(nav::node from) {
        for (int i = 0; i < 40; ++i) {
            const nav::node cell{static_cast<int32_t>(pick(map_.layers.size())), from.x + number(-40, 40) / (1 + i / 8),
                                 from.z + number(-40, 40) / (1 + i / 8)};
            if (map_.cell(cell).accepted)
                return cell;
        }
        return from;
    }
    khaoz_nav_vector point(nav::node cell) {
        const auto& grid = map_.layers[static_cast<std::size_t>(cell.layer)].grid;
        auto at = feet(cell);
        const auto jitter = [&] { return static_cast<float>(number(-1000, 1000)) * 0.0005F * grid.cell_size; };
        const int how = number(0, 19);
        if (how < 4)
            return at;
        if (how < 6) { // Half way between two levels, or beside the border of a cell.
            for (const auto& other : map_.layers)
                if (const auto state = other.cell(cell.x, cell.z); state.accepted && state.resting != at.y)
                    at.y = (at.y + state.resting) * 0.5F;
            at.x = std::nextafter(at.x + 0.5F * grid.cell_size, -std::numeric_limits<float>::infinity());
            return at;
        }
        if (how == 6)
            return {grid.origin_x + static_cast<float>(number(-3, grid.width + 3)) * grid.cell_size, at.y,
                    grid.origin_z + static_cast<float>(number(-3, grid.height + 3)) * grid.cell_size};
        return {at.x + jitter(), at.y + static_cast<float>(number(-300, 300)) * 0.001F, at.z + jitter()};
    }

    const nav::map& map_;
    std::mt19937 random_;
    std::vector<nav::node> stands_, cells_;
};

struct tally {
    std::array<std::size_t, 3> status{};
    std::size_t asked{}, refused{}, certified{}, differing{}, tied{}, expanded{}, certificates{};
};

struct random_run {
    unsigned seed;
    int questions;
};

tally ask_random(const nav_test::whole_map& whole, random_run run) {
    const auto [seed, questions] = run;
    const auto world = nav_test::load(nav_test::cut_and_read(whole));
    nav_test::world_judge judge(whole, world);
    random_questions random(judge.map(), seed);
    tally result;
    for (int i = 0; i < questions && !random.empty(); ++i) {
        const auto request = random.next();
        const auto areas = random.areas();
        const auto found = judge.compare(request, areas, random.quota());
        ++result.asked;
        if (judge.whole().state == nav::search_state::ready)
            ++result.status.at(static_cast<std::size_t>(judge.whole().status));
        else
            ++result.refused;
        result.certified += static_cast<std::size_t>(judge.whole().certified);
        result.differing += static_cast<std::size_t>(found.route);
        result.tied += static_cast<std::size_t>(found.tied);
        result.expanded += static_cast<std::size_t>(found.expanded);
        result.certificates += static_cast<std::size_t>(found.certified);
        if (found.tied)
            std::cout << "WORLD tie seed " << seed << " question " << i << " start " << request.start.x << ' '
                      << request.start.y << ' ' << request.start.z << '\n';
        if (found.route && result.differing < 4) {
            const auto& [whole_answer, answer] = std::pair(judge.whole(), judge.blocks());
            std::cout << "WORLD differs seed " << seed << " question " << i << " kind "
                      << static_cast<int>(request.goal.kind) << " areas " << areas << " limit " << request.cell_limit
                      << " state " << static_cast<int>(whole_answer.state) << '/' << static_cast<int>(answer.state)
                      << " status " << static_cast<int>(whole_answer.status) << '/' << static_cast<int>(answer.status)
                      << " price " << whole_answer.price << '/' << answer.price << " length "
                      << whole_answer.route.size() << '/' << answer.route.size() << " start " << request.start.x << ' '
                      << request.start.y << ' ' << request.start.z << '\n';
        }
    }
    return result;
}

void print(const std::string& name, nav::direction first, const tally& found) {
    std::cout << "WORLD " << name << " cut " << first.x << ' ' << first.z << " asked " << found.asked << " complete "
              << found.status[0] << " partial " << found.status[1] << " unreachable " << found.status[2] << " refused "
              << found.refused << " certified " << found.certified << " differing " << found.differing << " tied "
              << found.tied << " expanded_differs " << found.expanded << " certified_differs " << found.certificates
              << '\n';
}

template <class Work> double microseconds(Work work) {
    const auto started = std::chrono::steady_clock::now();
    work();
    return std::chrono::duration<double, std::micro>(std::chrono::steady_clock::now() - started).count();
}

template <class Work> double smallest(int rounds, Work work) {
    double best = std::numeric_limits<double>::infinity();
    for (int round = 0; round < rounds; ++round)
        best = std::min(best, microseconds(work));
    return best;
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

/// Runs both searches over the same questions in short rounds, one after the other, and keeps the smallest of each.
void time_searches(const nav_test::whole_map& whole, const std::shared_ptr<const nav::path_world>& world,
                   const std::vector<pair_case>& pairs, int rounds) {
    nav::search_workspace map_workspace;
    nav::world_workspace world_workspace;
    nav::ground_search map_search(map_workspace);
    nav::world_search world_search(world_workspace);
    const auto ask = [](auto& search, const auto& view, const std::vector<nav::search_request>& requests) {
        uint64_t expanded = 0;
        for (const auto& request : requests) {
            search.begin(view, request);
            search.run();
            expanded += search.result().expanded;
        }
        return expanded;
    };
    for (const int metres : {5, 30})
        for (const uint32_t areas : {0U, 4U}) {
            std::vector<nav::search_request> requests;
            for (const auto& pair : pairs)
                if (pair.metres == metres) {
                    nav::search_goal goal{};
                    goal.anchor = pair.to;
                    requests.push_back({pair.from, goal, 4096, false});
                }
            const nav::view map_view{whole.bodies[0]->owner, areas};
            const nav::world_view world_view{world, 0, areas};
            const auto expanded = ask(map_search, map_view, requests);
            const auto same = ask(world_search, world_view, requests);
            std::array best{std::numeric_limits<double>::infinity(), std::numeric_limits<double>::infinity()};
            for (int round = 0; round < rounds; ++round)
                for (int side = 0; side < 2; ++side) {
                    const auto spent =
                        (round + side) % 2 == 0
                            ? microseconds([&] { static_cast<void>(ask(map_search, map_view, requests)); })
                            : microseconds([&] { static_cast<void>(ask(world_search, world_view, requests)); });
                    auto& kept = best.at(static_cast<std::size_t>((round + side) % 2));
                    kept = std::min(kept, spent);
                }
            const auto count = static_cast<double>(requests.size());
            std::cout << "WORLD time " << metres << " m areas " << areas << " whole_us " << best[0] / count
                      << " blocks_us " << best[1] / count << " change " << 100.0 * (best[1] / best[0] - 1.0)
                      << " % expanded " << expanded << ' ' << same << '\n';
        }
}

/// Copies of a map beside each other, far enough apart that none leads into the next, until they have so many blocks.
struct copied_world {
    nav::world_identity identity;
    std::vector<std::shared_ptr<const nav::block>> blocks;
};

copied_world copies_of(const nav_test::cut_pieces& pieces, std::size_t wanted) {
    copied_world result{nav_test::identity_of(pieces), {}};
    result.identity.squares.clear();
    const auto& frame = result.identity.frame;
    result.identity.frame.edge = {frame.edge.min_x, frame.edge.min_z, frame.edge.min_x + 8192.0F, frame.edge.max_z};
    for (int32_t shift = 0; result.blocks.size() < wanted; shift += 16)
        for (auto [place, facts] : pieces.squares) {
            facts.x += shift;
            facts.frame = result.identity.frame;
            result.identity.squares.push_back({facts.x, facts.z});
            for (auto& block : nav::make_blocks(facts, 0xffffU))
                if (block->ground().size() != 0)
                    result.blocks.push_back(std::move(block));
        }
    std::ranges::sort(result.identity.squares);
    return result;
}

void time_lists(const nav_test::cut_pieces& pieces) {
    for (const std::size_t wanted : {std::size_t{1}, std::size_t{5000}}) {
        const auto copied = copies_of(pieces, wanted);
        const auto empty = nav::path_world::create(copied.identity);
        std::shared_ptr<const nav::path_world> world, next;
        std::cout << "WORLD list blocks " << copied.blocks.size() << " from_nothing_us "
                  << smallest(3, [&] { world = empty->with(copied.blocks); });
        // The five by five blocks around one place, as a player who walks brings them.
        const auto middle = copied.blocks[copied.blocks.size() / 2]->place();
        std::vector<std::shared_ptr<const nav::block>> some;
        for (const auto& block : copied.blocks)
            if (std::abs(block->place().x - middle.x) <= 2 && std::abs(block->place().z - middle.z) <= 2)
                some.push_back(block);
        std::cout << " again_with " << some.size() << " us " << smallest(9, [&] { next = world->with(some); })
                  << " bytes " << world->storage_bytes() << '\n';
        if (wanted == 1) {
            std::vector<double> joined;
            joined.reserve(copied.blocks.size());
            for (const auto& block : copied.blocks)
                joined.push_back(smallest(3, [&] { static_cast<void>(nav::join_block(*world, block)); }));
            std::ranges::sort(joined);
            std::cout << "WORLD one block among its neighbours_us middle " << joined[joined.size() / 2] << " largest "
                      << joined.back() << '\n';
        }
    }
}

} // namespace

TEST_SUITE("nav_world_diagnostic") {

    TEST_CASE("random questions give the same raw routes over a whole map and over its blocks") {
        const auto count = environment("KHAOZ_NAV_WORLD_QUESTIONS");
        if (count.empty())
            return;
        const int questions = std::stoi(count);
        const auto only = environment("KHAOZ_NAV_WORLD_CUT");
        const auto wanted = [&](int cut) { return only.empty() || std::stoi(only) == cut; };
        const auto folder = environment("KHAOZ_GROUND_CORPUS_SETS");
        for (const auto& entry : std::filesystem::directory_iterator(folder.empty() ? "." : folder)) {
            if (entry.path().extension() != ".kenc")
                continue;
            const loaded_map map(entry.path());
            const int width = map.corpus.capture.width / 2;
            const int height = map.corpus.capture.height / 2;
            const std::array<nav::direction, 4> cuts{{{0, 0}, {-1, -1}, {-width, 7}, {-width, -height}}};
            for (int cut = 0; cut < 4; ++cut)
                if (wanted(cut)) {
                    const auto first = cuts.at(static_cast<std::size_t>(cut));
                    const auto found = ask_random(map.at(first), {static_cast<unsigned>(cut) + 1, questions});
                    CHECK(found.differing == 0);
                    print(entry.path().stem().string(), first, found);
                }
        }
        if (const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty()) {
            const loaded_map map(path);
            const auto [x, z] = map.own_place();
            const std::array<nav::direction, 4> cuts{{{x, z}, {x + 1, z + 1}, {x + 32, z}, {x + 131, z + 77}}};
            for (int cut = 0; cut < 4; ++cut)
                if (wanted(cut)) {
                    const auto first = cuts.at(static_cast<std::size_t>(cut));
                    const auto found = ask_random(map.at(first), {static_cast<unsigned>(cut) + 11, questions});
                    CHECK(found.differing == 0);
                    print("private", first, found);
                }
        }
    }

    TEST_CASE("measures the search over a whole map and over its blocks in turn, and how long a list takes") {
        const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL");
        const auto file = environment("KHAOZ_NAV_ROUTE_PAIRS");
        const auto rounds = environment("KHAOZ_NAV_WORLD_ROUNDS");
        if (path.empty() || file.empty() || rounds.empty())
            return;
        const loaded_map map(path);
        const auto whole = map.at(map.own_place());
        const auto pieces = nav_test::cut_and_read(whole);
        const auto world = nav_test::load(pieces);
        whole.bodies[0]->owner->exclusions->prepare(*whole.bodies[0]->owner, 4);
        time_lists(pieces);
        time_searches(whole, world, read_pairs(file), std::stoi(rounds));
    }
}
