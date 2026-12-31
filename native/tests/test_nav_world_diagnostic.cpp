#include "nav_corpus_reader.hpp"
#include "nav_random_questions.hpp"
#include "nav_world_fixture.hpp"
#include "nav_world_judge.hpp"
#include "worlddata/nav/exclusions.hpp"
#include "worlddata/nav/path_world_store.hpp"
#include "worlddata/nav/route_query.hpp"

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

struct tally {
    std::array<std::size_t, 3> status{};
    std::size_t asked{}, refused{}, certified{}, differing{}, tied{}, expanded{}, certificates{};
};

struct random_run {
    unsigned seed;
    int questions;
};

class stream_judge {
  public:
    stream_judge(const nav_test::cut_pieces& pieces, unsigned seed) : pieces_(pieces), full_(nav_test::load(pieces)) {
        starts_[0] = nav::path_world::create(nav_test::identity_of(pieces));
        std::vector<std::shared_ptr<const nav::block>> available;
        for (const auto& [place, data] : pieces.blocks)
            if (full_->exists(place))
                available.push_back(data);
        std::mt19937 random(seed);
        for (std::size_t order = 1; order < starts_.size(); ++order) {
            std::shuffle(available.begin(), available.end(), random);
            starts_[order] = starts_[0]->with(std::span(available).first(available.size() / 4));
        }
    }

    void ask(nav::search_request request, uint32_t areas, const nav_test::world_judge& judge, bool straighten = true) {
        chosen_.clear();
        for (const auto cell : request.goal.cells) {
            const auto [rank, x, z] = judge.in_world(cell);
            chosen_.push_back({rank, x, z, {}});
        }
        const nav::route_question question{request, chosen_, straighten};
        reference_.begin({full_, 0, areas}, question);
        reference_.run(0, nullptr);
        for (const auto& start : starts_) {
            auto list = start;
            streamed_.begin({list, 0, areas}, question);
            streamed_.run(0, nullptr);
            while (streamed_.state() == nav::route_state::missing_block) {
                const auto place = streamed_.result().missing;
                REQUIRE_FALSE(list->stored(place));
                const std::array put{pieces_.blocks.at(place)};
                list = list->with(put);
                streamed_.take_list({list, 0, areas}, false);
                streamed_.run(0, nullptr);
                ++stops;
            }
            ++asked;
            if (!same()) {
                if (differences < 3)
                    std::cout << "STREAM mismatch " << static_cast<unsigned>(reference_.state()) << ' '
                              << static_cast<unsigned>(streamed_.state()) << " from " << request.start.x << ' '
                              << request.start.z << " goal " << request.goal.anchor.x << ' ' << request.goal.anchor.z
                              << " prices " << reference_.result().price << ' ' << streamed_.result().price << '\n';
                ++differences;
            }
        }
    }

    std::size_t asked{}, stops{}, differences{};

  private:
    [[nodiscard]] bool same() const {
        const auto& left = reference_.result();
        const auto& right = streamed_.result();
        return reference_.state() == streamed_.state() && left.status == right.status &&
               std::bit_cast<uint64_t>(left.price) == std::bit_cast<uint64_t>(right.price) &&
               left.raw_count == right.raw_count && left.straightened == right.straightened &&
               std::ranges::equal(left.route, right.route, [](const auto& a, const auto& b) {
                   return a.cell == b.cell && nav::same_bits(a.x, b.x) && nav::same_bits(a.z, b.z) &&
                          a.incoming == b.incoming && a.new_level == b.new_level;
               });
    }

    const nav_test::cut_pieces& pieces_;
    std::shared_ptr<const nav::path_world> full_;
    std::array<std::shared_ptr<const nav::path_world>, 5> starts_;
    std::vector<khaoz_nav_cell> chosen_;
    nav::ground_route<nav::world_ground> reference_, streamed_;
};

tally ask_random(const nav_test::whole_map& whole, random_run run,
                 std::span<const nav_corpus::path_question> recorded) {
    const auto [seed, questions] = run;
    const auto pieces = nav_test::cut_and_read(whole);
    const auto world = nav_test::load(pieces);
    nav_test::world_judge judge(whole, world);
    std::optional<stream_judge> stream;
    if (!environment("KHAOZ_NAV_STREAM_JUDGE").empty())
        stream.emplace(pieces, seed);
    nav_test::random_questions random(judge.map(), seed);
    tally result;
    for (int i = 0; i < questions && !random.empty(); ++i) {
        const auto request = random.next();
        const auto areas = random.areas();
        const auto found = judge.compare(request, areas, random.quota());
        if (stream)
            stream->ask(request, areas, judge);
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
    if (stream) {
        const auto random_count = stream->asked;
        for (const auto& path : recorded)
            stream->ask(path.request, path.exclusions, judge, path.straighten);
        std::cout << "STREAM " << random_count << " random and " << stream->asked - random_count
                  << " recorded questions, " << stream->stops << " missing operations, " << stream->differences
                  << " differences\n";
        CHECK(stream->differences == 0);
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
            for (auto& relied : facts.relied)
                relied.place.x += shift * nav::square_side_blocks;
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
        std::vector<nav::block_place> selection;
        for (const std::size_t total : {std::size_t{1}, std::size_t{9}, std::size_t{25}}) {
            selection.clear();
            for (const auto& block : std::span(copied.blocks).first(total))
                selection.push_back(block->place());
            const auto fewer = world->with({}, selection);
            const auto remove = smallest(7, [&] { next = world->with({}, selection); });
            const auto add = smallest(7, [&] { next = fewer->with(std::span(copied.blocks).first(total)); });
            std::cout << "WORLD update " << copied.blocks.size() << " blocks " << total << " remove_us " << remove
                      << " add_us " << add << '\n';
        }
        if (wanted == 1) {
            std::vector<double> joined;
            joined.reserve(copied.blocks.size());
            for (const auto& block : copied.blocks)
                joined.push_back(smallest(3, [&] { static_cast<void>(nav::join_block(*world, *block)); }));
            std::ranges::sort(joined);
            std::cout << "WORLD one block among its neighbours_us middle " << joined[joined.size() / 2] << " largest "
                      << joined.back() << '\n';
        }
    }
}

void check_swaps() {
    nav_test::level_map flat(140, 5);
    flat.fill(0, 0.0F);
    const nav_test::loaded_world loaded(flat);
    const nav::route_question ask{loaded.question({0, 2, 2}, {0, 14, 2}), {}, true};
    const std::array read{nav::block_place{0, 0}};
    const std::array unread{nav::block_place{2, 0}};
    const auto without_read = loaded.world->with({}, read);
    const auto without_unread = loaded.world->with({}, unread);
    const auto equal = loaded.world->with({});
    const nav::world_view selected{loaded.world, 0, 0};
    nav::ground_route<nav::world_ground> progress;
    progress.begin(selected, ask);
    unsigned slices = 0;
    while (progress.state() == nav::route_state::running) {
        std::array<nav::ground_route<nav::world_ground>, 3> trial;
        for (auto& route : trial) {
            route.begin(selected, ask);
            for (unsigned i = 0; i < slices; ++i)
                route.run(1, nullptr);
            REQUIRE(route.state() == nav::route_state::running);
        }

        auto& [unchanged, beyond, different] = trial;
        unchanged.take_list({equal, 0, 0}, false);
        beyond.take_list({without_unread, 0, 0}, false);
        different.take_list({without_read, 0, 0}, false);
        CHECK(different.state() == (slices < 3 ? nav::route_state::running : nav::route_state::changed));
        CHECK(unchanged.run(0, nullptr) == beyond.run(0, nullptr));
        REQUIRE(unchanged.state() == nav::route_state::finished);
        REQUIRE(beyond.state() == nav::route_state::finished);
        CHECK(unchanged.result().status == nav::search_status::complete);
        CHECK(unchanged.result().price == beyond.result().price);
        CHECK(std::ranges::equal(unchanged.result().route, beyond.result().route, {}, &nav::raw_waypoint::cell,
                                 &nav::raw_waypoint::cell));
        ++slices;
        progress.run(1, nullptr);
    }
    std::cout << "STREAM snapshot swaps at " << slices << " slices\n";
}

void profile_stops() {
    nav_test::level_map flat(768, 5);
    flat.fill(0, 0.0F);
    const nav_test::loaded_world held(flat);
    const nav::route_question question{held.question({0, 2, 2}, {0, 766, 2}), {}, true};
    constexpr int missing_count = 10;
    std::array<nav::block_place, missing_count> removed{};
    for (int x = 1; x <= missing_count; ++x)
        removed[static_cast<std::size_t>(x - 1)] = {x, 0};
    std::array<std::shared_ptr<const nav::path_world>, missing_count + 1> lists;
    lists[0] = held.world->with({}, removed);
    for (std::size_t i = 0; i < removed.size(); ++i) {
        const std::array put{held.pieces.blocks.at(removed[i])};
        lists[i + 1] = lists[i]->with(put);
    }
    nav::route_query search;
    std::size_t running_bytes = 0;
    const auto sliced = [&] {
        search.begin({lists[0], 0, 0}, question);
        search.run(0);
        std::size_t hits = 0;
        for (std::size_t i = 1; i < lists.size() && search.state() == nav::route_state::missing_block; ++i) {
            ++hits;
            search.take_list({lists[i], 0, 0}, false);
            search.run(0);
            if (i == 1)
                running_bytes = search.storage_bytes();
        }
        return hits;
    };
    const auto loaded = [&] {
        search.begin({held.world, 0, 0}, question);
        search.run(0);
    };
    loaded();
    CHECK(sliced() == removed.size());
    CHECK(search.result().status == nav::search_status::complete);
    std::array<double, 2> best{std::numeric_limits<double>::infinity(), std::numeric_limits<double>::infinity()};
    for (unsigned round = 0; round < 8; ++round)
        for (unsigned side = 0; side < 2; ++side) {
            const auto index = (round + side) % 2;
            const auto time = index == 0 ? microseconds(loaded) : microseconds(sliced);
            best[index] = std::min(best[index], time);
        }

    const auto budget = std::make_shared<nav::world_budget>(nav::default_old_block_bytes);
    const auto store = std::make_shared<nav::path_world_store>(budget, held.world);
    const auto selected = store->select(0, 0, std::make_shared<nav::route_query>());
    const auto route = store->keep_route(*selected.pin, question.search.start, search.result().route);
    const auto keep_bytes =
        sizeof(nav::world_hold) + route->blocks().size() * sizeof(std::shared_ptr<const nav::block>);
    std::cout << "WORLD ten stops_us " << best[1] << " loaded_us " << best[0] << " stopped_bytes " << running_bytes
              << " route_hold_bytes_lower_bound " << keep_bytes << " held_blocks " << route->blocks().size() << '\n';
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
                    const auto found =
                        ask_random(map.at(first), {static_cast<unsigned>(cut) + 1, questions}, map.corpus.paths);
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
                    const auto found =
                        ask_random(map.at(first), {static_cast<unsigned>(cut) + 11, questions}, map.corpus.paths);
                    CHECK(found.differing == 0);
                    print("private", first, found);
                }
        }
    }

    TEST_CASE("rebinds equal and changed lists at every route slice") {
        if (!environment("KHAOZ_NAV_STREAM_SWAPS").empty())
            check_swaps();
    }

    TEST_CASE("measures a path that resumes ten times") {
        if (!environment("KHAOZ_NAV_STREAM_PROFILE").empty())
            profile_stops();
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
