#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "worlddata/nav/piece_refusal.hpp"

#include <cstdlib>
#include <filesystem>
#include <iostream>
#include <string>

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

void check(const nav_test::difference& found) {
    CHECK(found.columns == 0);
    CHECK(found.water == 0);
    CHECK(found.cells == 0);
    CHECK(found.steps == 0);
    CHECK(found.notes == 0);
    CHECK(found.links == 0);
    CHECK(found.resting == 0);
    CHECK(found.areas == 0);
    CHECK(found.refusals == 0);
    CHECK(found.digests == 0);
}

struct corpus_map {
    nav_corpus::corpus corpus;
    nav_test::token token;

    explicit corpus_map(const std::filesystem::path& file) : corpus(nav_corpus::read(file)) {
        const auto input = corpus.descriptor();
        REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
    }
    [[nodiscard]] nav_test::whole_map at(int x, int z) const { return {{token.hold()}, {}, {}, {x, z}, {}}; }
};

/// Asks every recorded question and line of the whole map and of its loaded blocks.
void replay(const corpus_map& map, const nav_test::whole_map& whole, const nav_test::cut_pieces& pieces) {
    nav_test::world_judge judge(whole, nav_test::load(pieces));
    for (std::size_t i = 0; i < map.corpus.paths.size(); ++i) {
        CAPTURE(i);
        const auto& path = map.corpus.paths[i];
        const auto found = judge.compare(path.request, path.exclusions, i % 3 == 0 ? 7 : 0);
        CHECK_FALSE(found.route);
        CHECK_FALSE(found.tied);
        // Where the whole map knows without a search that there is no way, the blocks may open cells to find out.
        const bool searched = judge.whole().certified && !judge.blocks().certified;
        CHECK((searched || !(found.expanded || found.certified)));
        CHECK(judge.blocks().status == path.answer.status);
    }
    nav_test::answer_judge answers(map.token.value, whole, pieces);
    for (std::size_t i = 0; i < map.corpus.paths.size(); ++i) {
        CAPTURE(i);
        const auto& path = map.corpus.paths[i];
        const auto found = answers.compare({path.request, path.exclusions, path.straighten, i % 7 == 0 ? 97U : 0U});
        CHECK_FALSE(found.answer);
        CHECK_FALSE(found.tied);
        CHECK(answers.blocks().route.size() == path.answer.final_route.size());
    }
    for (const auto& probe : map.corpus.segments) {
        const auto rule = probe.kind == nav_corpus::question_kind::walk ? uint32_t{KHAOZ_NAV_SEGMENT_WALK}
                                                                        : uint32_t{KHAOZ_NAV_SEGMENT_FOOTPRINT};
        CHECK(answers.compare(std::span(&probe.segment, 1), probe.exclusions, rule) == 0);
    }
}

nav_test::difference judge(const corpus_map& map, int x, int z) {
    CAPTURE(x);
    CAPTURE(z);
    const auto whole = map.at(x, z);
    try {
        const auto pieces = cut_and_read(whole);
        const auto found = compare(whole, pieces);
        check(found);
        replay(map, whole, pieces);
        return found;
    } catch (const nav_test::nav::piece_refused& refused) {
        FAIL("refused ", refused.detail.reason, " in ", refused.detail.section, " at ", refused.detail.x, " ",
             refused.detail.z);
    }
    return {};
}

} // namespace

TEST_SUITE("nav_pieces_corpus") {

    TEST_CASE("every fact and every recorded route of the recorded maps comes back out of their pieces") {
        auto folder = environment_path("KHAOZ_GROUND_CORPUS_SETS");
        if (folder.empty())
            folder = ".";
        const bool every_cut = !environment_path("KHAOZ_NAV_PIECE_EVERY_CUT").empty();
        std::size_t files = 0, cells = 0, links = 0;
        for (const auto& entry : std::filesystem::directory_iterator(folder)) {
            if (entry.path().extension() != ".kenc")
                continue;
            INFO(entry.path().filename().string());
            const corpus_map map(entry.path());
            const int width = map.corpus.capture.width / 2;
            const int height = map.corpus.capture.height / 2;
            // Whole in one block, over the corner of four squares, the same one cell on, over a corner of blocks only,
            // and far into the negative squares with a cut along one side.
            std::vector<std::pair<int, int>> cuts{
                {8, 8}, {-width, -height}, {-width - 1, 1 - height}, {64 - width, 192 - height}, {-512 - width, -740}};
            for (int x = every_cut ? -2 * width : 0; x < 0; ++x)
                for (int z = -2 * height; z < 0; ++z)
                    cuts.emplace_back(x, z);
            for (const auto& [x, z] : cuts) {
                const auto found = judge(map, x, z);
                cells += found.compared_cells;
                links += found.compared_links;
            }
            ++files;
        }
        CHECK(files == 12);
        CHECK(cells > 0);
        CHECK(links > 0);
        if (every_cut)
            std::cout << "PIECES every cut cells " << cells << " links " << links << '\n';

        if (const auto path = environment_path("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty()) {
            const corpus_map map(path);
            const auto column = [&](float minimum) {
                return static_cast<int>(std::lround(minimum / map.corpus.capture.cell_size));
            };
            const int x = column(map.corpus.capture.min_x);
            const int z = column(map.corpus.capture.min_z);
            const auto shift = environment_path("KHAOZ_NAV_PIECE_SHIFT").string();
            const int by = shift.empty() ? 0 : std::stoi(shift);
            const auto found = judge(map, x + by, z + by);
            std::cout << "PIECES private shift " << by << " cells " << found.compared_cells << " links "
                      << found.compared_links << " notes " << found.notes_written << " components " << found.components
                      << '\n';
        }
    }
}
