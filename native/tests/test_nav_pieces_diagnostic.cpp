#include "nav_corpus_reader.hpp"
#include "nav_level_map.hpp"
#include "worlddata/nav/block_walk.hpp"
#include "worlddata/nav/exclusions.hpp"
#include "worlddata/nav/piece_refusal.hpp"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <numeric>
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

void report(const char* name, std::vector<double> values) {
    if (values.empty())
        return;
    std::ranges::sort(values);
    double sum = 0;
    for (const double value : values)
        sum += value;
    std::cout << "PIECES " << name << " count " << values.size() << " smallest " << values.front() << " middle "
              << values[values.size() / 2] << " largest " << values.back() << " sum " << sum << '\n';
}

/// Levels of plateaus over each other with holes, drops of any reach, areas and closed surfaces.
nav_test::level_map random_map(std::mt19937& random) {
    const auto number = [&](int low, int high) {
        return low + static_cast<int>(random() % static_cast<unsigned>(high - low + 1));
    };
    const auto count = static_cast<std::size_t>(number(1, 4));
    nav_test::level_map map(number(3, 90), number(3, 40), count);
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x) {
            // The levels swap places from field to field, so that a rank changes within a layer.
            const auto turn = static_cast<std::size_t>((x / 7 + z / 5) % 3 == 0);
            for (std::size_t level = 0; level < count; ++level)
                if (number(0, 9) != 0)
                    map.at({(level + turn) % count, x, z}) =
                        static_cast<float>(level) * 0.75F + static_cast<float>(number(0, 2)) * 0.125F;
            if (number(0, 15) == 0)
                map.areas[{x, z}] = 1U << static_cast<unsigned>(number(0, 3));
            if (number(0, 15) == 0)
                map.closed[{x, z}] = {{-9.0F, 1.0F, 0}};
        }
    std::vector<std::tuple<std::size_t, int, std::size_t, int, int, int>> seen;
    for (int i = 0; i < 60; ++i) {
        const auto pick = [&] {
            return nav_test::level_place{static_cast<std::size_t>(number(0, static_cast<int>(count) - 1)),
                                         number(0, map.width - 1), number(0, map.height - 1)};
        };
        const auto from = pick();
        const auto to = pick();
        const std::tuple key{from.level, from.x + 1000 * from.z, to.level, to.x, to.z, 0};
        if (!(map.at(from) > map.at(to)) || (from.x == to.x && from.z == to.z) || std::ranges::count(seen, key) != 0)
            continue;
        seen.push_back(key);
        map.link(number(0, 1) == 0 ? KHAOZ_NAV_LINK_DROP : KHAOZ_NAV_LINK_HOP, from, to);
    }
    return map;
}

} // namespace

TEST_SUITE("nav_pieces_diagnostic") {

    TEST_CASE("random maps come back out of their pieces and give the same bytes with their layers in another order") {
        const auto rounds = environment("KHAOZ_NAV_PIECE_ROUNDS");
        if (rounds.empty())
            return;
        std::size_t cells = 0, links = 0, notes = 0;
        for (unsigned seed = 0; seed < static_cast<unsigned>(std::stoul(rounds)); ++seed) {
            CAPTURE(seed);
            std::mt19937 random(seed);
            const auto map = random_map(random);
            const nav::direction first{static_cast<int32_t>(random() % 700) - 350,
                                       static_cast<int32_t>(random() % 700) - 350};
            std::vector<std::size_t> order(map.levels.size());
            std::iota(order.rbegin(), order.rend(), std::size_t{0});
            nav_test::token plain, turned;
            plain.value = map.create();
            turned.value = map.create(order);
            try {
                const nav_test::whole_map whole{{plain.hold()}, {}, {}, first};
                const auto pieces = nav_test::cut_and_read(whole);
                const auto found = nav_test::compare(whole, pieces);
                CHECK(found.total() == 0);
                CHECK(pieces.files == nav_test::cut_and_read({{turned.hold()}, {}, {}, first}).files);
                cells += found.compared_cells;
                links += found.compared_links;
                notes += found.notes_written;
            } catch (const nav::piece_refused& refused) {
                FAIL_CHECK("refused ", refused.detail.reason, " at ", refused.detail.x, " ", refused.detail.z);
            }
        }
        std::cout << "PIECES random cells " << cells << " links " << links << " notes " << notes << '\n';
    }

    TEST_CASE("measures the squares and blocks of the private map and leaves its files in a folder") {
        const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL");
        const auto folder = environment("KHAOZ_NAV_PIECE_FOLDER");
        if (path.empty() || folder.empty())
            return;
        std::filesystem::create_directories(folder);
        auto corpus = nav_corpus::read(path);
        const auto input = corpus.descriptor();
        nav_test::token token;
        REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
        const auto held = token.hold();
        const auto& capture = held->owner->columns;
        const auto column = [&](float minimum) { return static_cast<int>(std::lround(minimum / capture.cell_size)); };
        const nav_test::whole_map whole{{held}, {}, {}, {column(capture.min_x), column(capture.min_z)}};
        const auto cut = whole.cut();
        std::cout << "PIECES planes_us "
                  << microseconds([&] { held->owner->exclusions->prepare(*held->owner, ~uint32_t{0}); }) << '\n';

        std::vector<double> raw, cut_us, write_us, read_us, blocks_us, areas_us, block_bytes, square_bytes, full_bytes;
        std::vector<double> components, outer, planes, covers;
        const auto square = [](int32_t column) { return nav::floored<nav::square_side>(column); };
        for (auto z = square(whole.first.z); z <= square(whole.first.z + capture.height - 1); ++z)
            for (auto x = square(whole.first.x); x <= square(whole.first.x + capture.width - 1); ++x) {
                nav::square_facts facts;
                cut_us.push_back(smallest(2, [&] { facts = cut.square({x, z}, 7); }));
                if (std::ranges::all_of(facts.blocks,
                                        [](const auto& block) { return block.ground.surfaces.empty(); })) {
                    cut_us.pop_back();
                    continue;
                }
                std::vector<std::byte> file;
                write_us.push_back(smallest(3, [&] { file = nav::write_square(facts); }));
                raw.push_back(static_cast<double>(file.size()));
                std::ofstream stored(std::filesystem::path(folder) /
                                         ("s_" + std::to_string(x) + "_" + std::to_string(z) + ".nav"),
                                     std::ios::binary);
                for (const auto byte : file)
                    stored.put(std::to_integer<char>(byte));
                nav::square_facts read;
                const auto expected = nav_test::expected_of(facts);
                read_us.push_back(smallest(3, [&] { read = nav::read_square(file, expected); }));
                std::vector<std::shared_ptr<const nav::block>> blocks;
                const auto hash = nav::square_hash(file);
                blocks_us.push_back(smallest(3, [&] { blocks = nav::make_blocks(read, hash, 0xffffU); }) / 16);
                double total = 0;
                for (const auto& block : blocks) {
                    const auto bytes = static_cast<double>(block->storage_bytes());
                    total += bytes;
                    if (block->ground().size() == 0)
                        continue;
                    block_bytes.push_back(bytes);
                    if (block->ground().size() == nav::block_columns)
                        full_bytes.push_back(bytes);
                    const auto& body = block->bodies()[0];
                    areas_us.push_back(smallest(5, [&] { static_cast<void>(nav::connect_stands(body)); }));
                    components.push_back(body.component_count());
                    outer.push_back(static_cast<double>(body.outer_stands().size()));
                }
                square_bytes.push_back(total);
                for (const auto& block : read.blocks) {
                    planes.push_back(static_cast<double>(block.bodies[0].refusals.size()));
                    covers.push_back(
                        static_cast<double>(std::ranges::count_if(block.ground.surfaces, [](const auto& s) {
                            return s.areas != 0 || s.headroom != std::numeric_limits<float>::infinity();
                        })));
                }
            }
        report("file_raw_bytes", raw);
        report("square_from_map_us", cut_us);
        report("square_to_bytes_us", write_us);
        report("bytes_to_checked_facts_us", read_us);
        report("facts_to_one_block_us", blocks_us);
        report("areas_of_one_block_us", areas_us);
        report("block_bytes", block_bytes);
        report("block_bytes_with_one_surface_each", full_bytes);
        report("square_of_16_blocks_bytes", square_bytes);
        report("components_of_a_block", components);
        report("outer_stands_of_a_block", outer);
        report("refusal_planes_of_a_block", planes);
        report("covered_surfaces_of_a_block", covers);
    }
}
