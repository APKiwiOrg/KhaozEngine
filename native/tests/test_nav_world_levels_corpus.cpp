#include "environment.hpp"
#include "nav_answer_judge.hpp"
#include "nav_corpus_reader.hpp"
#include "nav_random_questions.hpp"

#include <algorithm>
#include <filesystem>
#include <iostream>
#include <string>
#include <vector>

namespace {

namespace nav = nav_test::nav;

/// Puts a body on the end of each leg of a route, where it rests there, and counts the ends that are not on their
/// level.
class leg_ends {
  public:
    explicit leg_ends(khaoz_worldstore_token world) : world_(world) {}

    void ask(khaoz_nav_vector start, const nav_test::answered_route& route) {
        khaoz_nav_stand from{0, 0, KHAOZ_NAV_NO_RANK};
        for (std::size_t i = 0; i < route.stands.size(); ++i) {
            const auto& end = route.route[i];
            const auto& way = route.stands[i];
            const khaoz_nav_rest_point point{end.x, end.z, way.stand};
            khaoz_nav_rest rest{};
            REQUIRE(khaoz_nav_rest_heights(world_, &point, 1, &rest) == KHAOZ_OK);
            REQUIRE(rest.state == KHAOZ_NAV_REST_FOUND);
            const khaoz_nav_leg_body body{from, start.x, start.z, way, {end.x, rest.height, end.z}};
            khaoz_nav_world_verdict verdict{};
            REQUIRE(khaoz_nav_world_check_levels(world_, &body, 1, &verdict) == KHAOZ_OK);
            ++legs;
            new_levels += static_cast<std::size_t>(way.new_level != 0);
            if (verdict.verdict != KHAOZ_NAV_VERDICT_YES) {
                ++refused;
                MESSAGE("leg ", i, " ends at ", end.x, ' ', rest.height, ' ', end.z);
            }
            from = way.stand;
        }
    }

    std::size_t legs{}, new_levels{}, refused{};

  private:
    khaoz_worldstore_token world_;
};

} // namespace

TEST_SUITE("nav_world_levels_corpus") {

    TEST_CASE("a body at the end of any leg is on the level of that leg, or it would wait there for ever") {
        std::vector<std::filesystem::path> files;
        if (const auto path = khaoz::test::env_value("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty())
            files.emplace_back(path);
        else
            for (const auto& entry : std::filesystem::directory_iterator("."))
                if (entry.path().extension() == ".kenc")
                    files.push_back(entry.path());
        std::ranges::sort(files);
        REQUIRE_FALSE(files.empty());
        std::size_t new_levels = 0;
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
            leg_ends ends(world.value());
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
            CHECK(ends.legs > 0);
            CHECK(ends.refused == 0);
            new_levels += ends.new_levels;
            const auto& body = whole.bodies[0]->owner->body;
            std::cout << "LEG ENDS " << set << " legs " << ends.legs << " to a new level " << ends.new_levels
                      << " refused " << ends.refused << " body " << body.radius << ' ' << body.height << ' '
                      << body.step << '\n';
        }
        CHECK(new_levels > 0);
    }
}
