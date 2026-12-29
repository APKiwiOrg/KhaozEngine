#include "nav_corpus_reader.hpp"
#include "nav_test_fixture.hpp"
#include "worlddata/nav/segment.hpp"

#include <chrono>
#include <cstdlib>
#include <filesystem>
#include <iostream>
#include <map>
#include <memory>
#include <string>

using namespace khaoz::worlddata::nav;

namespace {

using clock_type = std::chrono::steady_clock;

std::string environment(const char* name) {
#if defined(_MSC_VER)
    char* raw = nullptr;
    std::size_t size = 0;
    if (_dupenv_s(&raw, &size, name) != 0 || raw == nullptr)
        return {};
    const std::unique_ptr<char, decltype(&std::free)> value(raw, std::free);
    return value.get();
#else
    const auto* value = std::getenv(name);
    return value ? std::string(value) : std::string{};
#endif
}

double elapsed_ns(clock_type::time_point from) {
    return std::chrono::duration<double, std::nano>(clock_type::now() - from).count();
}

std::size_t check_segments(const nav_corpus::corpus& corpus, khaoz_worldstore_token map_token, bool measure) {
    std::map<uint32_t, std::shared_ptr<const view>> views;
    double area4_ns = 0.0;
    for (const auto& probe : corpus.segments) {
        if (views.contains(probe.exclusions))
            continue;
        nav_test::token view_token;
        const auto start = clock_type::now();
        REQUIRE(khaoz_nav_map_exclude(map_token, probe.exclusions, &view_token.value) == KHAOZ_OK);
        if (probe.exclusions == 4)
            area4_ns = elapsed_ns(start);
        views.emplace(probe.exclusions, view_token.hold());
    }
    if (measure && !views.contains(4)) {
        nav_test::token view_token;
        const auto start = clock_type::now();
        REQUIRE(khaoz_nav_map_exclude(map_token, 4, &view_token.value) == KHAOZ_OK);
        area4_ns = elapsed_ns(start);
    }

    double check_ns = 0.0;
    std::size_t tested = 0;
    for (const auto& probe : corpus.segments) {
        const auto& view = *views.at(probe.exclusions);
        const bool walk = probe.kind == nav_corpus::question_kind::walk;
        CAPTURE(tested);
        CAPTURE(probe.exclusions);
        const auto start = clock_type::now();
        segment_request direct(view, probe.segment, walk);
        const auto total = direct.advance();
        if (measure)
            check_ns += elapsed_ns(start);
        CHECK(direct.accepted() == probe.allowed);
        if (!measure) {
            segment_request sliced(view, probe.segment, walk);
            uint64_t work = 0;
            while (sliced.next() != operation::done) {
                const auto before = work_weight(sliced.next());
                const auto step = sliced.advance(1);
                REQUIRE(step == before);
                work += step;
            }
            CHECK(sliced.accepted() == probe.allowed);
            CHECK(work == total);
        }
        ++tested;
    }
    if (measure)
        std::cout << "KENC segments=" << tested << " mean_segment_ns=" << check_ns / static_cast<double>(tested)
                  << " area4_ns=" << area4_ns << '\n';
    return tested;
}

bool check_link_direct(const map& owner, const khaoz_nav_link& link, uint32_t areas) {
    const auto from = owner.layers[static_cast<std::size_t>(link.from_layer)].feet(link.from_x, link.from_z);
    const auto to = owner.layers[static_cast<std::size_t>(link.to_layer)].feet(link.to_x, link.to_z);
    const auto allows = [&](khaoz_nav_vector a, khaoz_nav_vector b) {
        return footprint_allows(owner, {a, b}, areas, footprint_rule::exclusions);
    };
    return link.terrain ? (link.areas & areas) == 0 && allows(from, from) && allows(to, to) : allows(from, to);
}

void check_planes(khaoz_worldstore_token token, uint32_t areas) {
    nav_test::token view_token;
    REQUIRE(khaoz_nav_map_exclude(token, areas, &view_token.value) == KHAOZ_OK);
    const auto view = view_token.hold();
    const auto& owner = *view->owner;
    const auto allows = [&](khaoz_nav_vector a, khaoz_nav_vector b) {
        return footprint_allows(owner, {a, b}, areas, footprint_rule::exclusions);
    };
    bool cells_equal = true;
    bool exits_equal = true;
    bool links_equal = true;
    for (const auto& grid : owner.layers) {
        for (int z = 0; z < grid.grid.height; ++z)
            for (int x = 0; x < grid.grid.width; ++x) {
                const auto* page = grid.page_at(x, z);
                if (!page)
                    continue;
                const auto at = page::offset(x, z);
                const auto& cell = page->cells[at];
                const auto from = grid.feet(x, z, cell);
                const auto refused = view->refused(*page, at);
                cells_equal &= refused.cell == (cell.accepted && !allows(from, from));
                uint8_t exits = 0;
                for (std::size_t i = 0; i < directions.size(); ++i)
                    if ((cell.exits & (1u << i)) && !allows(from, grid.feet(x + directions[i].x, z + directions[i].z)))
                        exits |= static_cast<uint8_t>(1u << i);
                exits_equal &= refused.exits == exits;
                for (const auto& link : page->links_at(at)) {
                    const auto index = static_cast<std::size_t>(&link - page->links.data());
                    links_equal &= view->refuses_link(*page, index) == !check_link_direct(owner, link, areas);
                }
            }
    }
    CAPTURE(areas);
    CHECK(cells_equal);
    CHECK(exits_equal);
    CHECK(links_equal);
}

} // namespace

TEST_SUITE("nav_corpus") {

    TEST_CASE("the managed ground corpus agrees with native footprint and directed segment checks") {
        const auto folder = environment("KHAOZ_GROUND_CORPUS_SETS");
        std::size_t tested = 0;
        for (const auto& file : std::filesystem::directory_iterator(folder.empty() ? "." : folder)) {
            if (file.path().extension() != ".kenc")
                continue;
            INFO(file.path().filename().string());
            auto corpus = nav_corpus::read(file.path());
            const auto input = corpus.descriptor();
            nav_test::token token;
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            tested += check_segments(corpus, token.value, false);
            for (unsigned bit = 0; bit < 32; ++bit)
                check_planes(token.value, uint32_t{1} << bit);
            check_planes(token.value, 5);
            check_planes(token.value, 0x80000000u);
        }
        CHECK(tested > 0);
        std::cout << "KENC fixture_segments=" << tested << '\n';

        if (const auto path = environment("KHAOZ_GROUND_CORPUS_NATIVE_REAL"); !path.empty()) {
            auto corpus = nav_corpus::read(path);
            const auto input = corpus.descriptor();
            nav_test::token token;
            const auto start = clock_type::now();
            REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK);
            const double create_ns = elapsed_ns(start);
            const auto view = token.hold();
            std::cout << "KENC create_ns=" << create_ns << " map_storage_bytes=" << view->owner->storage_bytes()
                      << " pages=" << view->owner->page_count << '\n';
            const auto known = view->owner->known_areas;
            const auto unknown = ~known;
            const auto absent = unknown & (0u - unknown);
            if (absent) {
                nav_test::token intrinsic_view;
                const auto intrinsic_start = clock_type::now();
                REQUIRE(khaoz_nav_map_exclude(token.value, absent, &intrinsic_view.value) == KHAOZ_OK);
                std::cout << "KENC intrinsic_ns=" << elapsed_ns(intrinsic_start) << '\n';
            }
            CHECK(check_segments(corpus, token.value, true) > 0);
            for (uint32_t bits = known; bits; bits &= bits - 1)
                check_planes(token.value, bits & (0u - bits));
            if (absent)
                check_planes(token.value, absent);
            const auto first = known & (0u - known);
            const auto remaining = known & ~first;
            const auto second = remaining ? remaining & (0u - remaining) : absent;
            if (first && second)
                check_planes(token.value, first | second);
            std::cout << "KENC verified_present_areas=" << known << " verified_absent_area=" << absent
                      << " verified_combined_areas=" << (first | second) << '\n';
        }
    }

} // TEST_SUITE
