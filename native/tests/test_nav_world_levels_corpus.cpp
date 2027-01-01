#include "environment.hpp"
#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "nav_random_questions.hpp"

#include <algorithm>
#include <filesystem>
#include <iostream>
#include <string>
#include <utility>
#include <vector>

namespace {

namespace nav = nav_test::nav;

/// Rests a body on every stand of the column in which a leg of a route ends, in its middle and near its corners, and
/// counts the answers that do not say whether it is the stand of the waypoint. On that one the feet are also a little
/// off, as those of a walking body are.
class leg_ends {
  public:
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): A token and a length.
    leg_ends(khaoz_worldstore_token world, float cell_size) : world_(world), aside_(cell_size * 0.48F) {}

    void ask(khaoz_nav_vector start, const nav_test::answered_route& route) {
        khaoz_nav_stand from{0, 0, KHAOZ_NAV_NO_RANK};
        for (std::size_t i = 0; i < route.stands.size(); ++i) {
            const auto& way = route.stands[i];
            ++legs;
            new_levels += static_cast<std::size_t>(way.new_level != 0);
            for (const auto& [x, z] :
                 {std::pair{0.0F, 0.0F}, {-1.0F, -1.0F}, {-1.0F, 1.0F}, {1.0F, -1.0F}, {1.0F, 1.0F}})
                ask_column({from,
                            start.x,
                            start.z,
                            way,
                            {route.route[i].x + x * aside_, 0.0F, route.route[i].z + z * aside_},
                            0,
                            {}});
            from = way.stand;
        }
    }

    std::size_t legs{}, new_levels{}, own{}, others{}, wrong{};

  private:
    void ask_column(khaoz_nav_leg_body body) {
        const auto rest_on = [&](uint32_t rank) {
            const khaoz_nav_rest_point point{body.feet.x, body.feet.z, {body.to.stand.x, body.to.stand.z, rank}};
            khaoz_nav_rest rest{};
            REQUIRE(khaoz_nav_rest_heights(world_, &point, 1, &rest) == KHAOZ_OK);
            return rest;
        };
        const auto end = rest_on(body.to.stand.rank);
        REQUIRE(end.state == KHAOZ_NAV_REST_FOUND);
        for (uint32_t rank = 0;; ++rank) {
            const auto rest = rest_on(rank);
            if (rest.state != KHAOZ_NAV_REST_FOUND)
                return;
            const bool on = rest.height == end.height;
            ++(on ? own : others);
            for (const float off : {0.0F, -0.01F, -0.001F, 0.001F, 0.01F}) {
                // Another stand is only judged at its very height.
                if (!on && off != 0.0F)
                    continue;
                body.feet.y = rest.height + off;
                khaoz_nav_world_verdict verdict{};
                REQUIRE(khaoz_nav_world_check_levels(world_, &body, 1, &verdict) == KHAOZ_OK);
                if (verdict.verdict == (on ? KHAOZ_NAV_VERDICT_YES : KHAOZ_NAV_VERDICT_NO))
                    continue;
                ++wrong;
                MESSAGE("rank ", rank, " beside ", body.to.stand.rank, " at ", body.feet.x, ", ", body.feet.y, ", ",
                        body.feet.z);
            }
        }
    }

    khaoz_worldstore_token world_;
    float aside_;
};

} // namespace

TEST_SUITE("nav_world_levels_corpus") {

    TEST_CASE(
        "where a leg ends a body is on its level when it rests on the stand of the waypoint, and on no other one") {
        std::vector<std::filesystem::path> files;
        if (const auto path = khaoz::test::env_value("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty())
            files.emplace_back(path);
        else
            for (const auto& entry : std::filesystem::directory_iterator("."))
                if (entry.path().extension() == ".kenc")
                    files.push_back(entry.path());
        std::ranges::sort(files);
        REQUIRE_FALSE(files.empty());
        std::size_t new_levels = 0, others = 0;
        for (const auto& file : files) {
            const auto set = file.stem().string();
            CAPTURE(set);
            auto corpus = nav_corpus::read(file);
            nav_test::token token;
            const auto input = corpus.descriptor();
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            const nav_test::whole_map whole{{token.hold()}, {}, {}, {-corpus.capture.width / 2, 7}, {}};
            const auto pieces = nav_test::cut_and_read(whole);
            const nav_test::world_token world(pieces);
            nav_test::answer_judge judge(token.value, whole, pieces);
            leg_ends ends(world.value(), whole.bodies[0]->owner->columns.cell_size);
            for (const auto& path : corpus.paths) {
                static_cast<void>(judge.compare({path.request, path.exclusions, path.straighten, 0}));
                ends.ask(path.request.start, judge.blocks());
            }
            nav_test::random_questions random(*whole.bodies[0]->owner, 5);
            for (int i = 0; i < 300; ++i) {
                auto request = random.next();
                request.cell_limit = 100'000;
                static_cast<void>(judge.compare({request, 0, i % 4 != 0, 0}));
                ends.ask(request.start, judge.blocks());
            }
            CHECK(ends.own > 0);
            CHECK(ends.wrong == 0);
            new_levels += ends.new_levels;
            others += ends.others;
            const auto& body = whole.bodies[0]->owner->body;
            std::cout << "LEG ENDS " << set << " legs " << ends.legs << " to a new level " << ends.new_levels
                      << " on the level " << ends.own << " on others " << ends.others << " wrong " << ends.wrong
                      << " body " << body.radius << ' ' << body.height << ' ' << body.step << '\n';
        }
        CHECK(new_levels > 0);
        CHECK(others > 0);
    }
}
