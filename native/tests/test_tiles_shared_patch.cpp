#include "counted_allocations.hpp"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_patch_fixture.hpp"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/layer.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <latch>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::patched_world;
using test::wire_field;

constexpr std::size_t tiles_in_region = 4096;
constexpr region_coord home{0, 0}, east{1, 0};
constexpr std::size_t ground_layers = 3, ground_bytes = tiles_in_region * 5, heights_bytes = tiles_in_region * 2;
constexpr std::uint8_t all_but_settings = 0x1f;

/// Three layers of a whole region on one plane.
test::region_draft ground(region_coord region, std::int16_t height = 25) {
    auto body = test::empty_region(region);
    auto& plane = body.planes.front();
    plane.heights.emplace(tiles_in_region, height);
    plane.underlay.emplace(tiles_in_region, std::uint16_t{9});
    plane.settings.emplace(tiles_in_region);
    return body;
}

const region_plane& ground_of(const version& snapshot, region_coord region) {
    const auto* body = find_region(snapshot, region);
    REQUIRE(body != nullptr);
    return body->planes.front();
}

block_usage plus(const block_usage& usage, std::size_t buffers, std::size_t bytes, std::size_t holders) {
    return {usage.blocks + buffers, usage.bytes + bytes, usage.holders + holders};
}

/// Six layers of other lengths on each of two planes, tags, null tags and null slots.
test::region_draft odd_region(region_coord region) {
    auto body = test::empty_region(region, 2);
    std::size_t length = 0;
    for (auto& plane : body.planes) {
        plane.heights.emplace(length++, std::int16_t{-3});
        plane.underlay.emplace(length++, std::uint16_t{0xfffe});
        plane.overlay.emplace(length++, std::uint16_t{7});
        plane.overlay_shape.emplace(length++, std::uint8_t{4});
        plane.overlay_rotation.emplace(length++, std::uint8_t{255});
        plane.settings.emplace(tiles_in_region + length++, std::uint8_t{1});
    }
    auto tree = test::stored_object("oak", {region.rx * 64 + 1, 2, 1}, -9);
    tree.tags = manifest_text_rows{std::string("tree"), std::nullopt};
    body.objects.emplace_back(tree);
    auto& gate = body.markers.emplace_back();
    gate.name = std::u16string(1, u'\xd800');
    gate.x = 3;
    return body;
}

struct shape_step {
    std::string_view name;
    test::product_input input;
    std::string canonical;
    bool all_residents = true;
};

/// The worlds of the fixture and of the trace steps, each in place of the one before.
std::vector<shape_step> shape_steps() {
    std::vector<shape_step> steps;
    steps.push_back({"a complete world", test::complete_world(), "complete"});
    auto edited = test::complete_world();
    test::set_tile(edited.residents.at(1).planes.front().settings, 9, 1);
    steps.push_back({"one edited region", edited, "edited"});
    steps.push_back({"the same regions in new buffers", edited, "edited"});
    std::swap(edited.residents.at(0), edited.residents.at(2));
    steps.push_back({"another order", edited, {}});
    auto partial = edited;
    partial.residents = {test::empty_region(home, 2)};
    auto& body = partial.residents.front();
    body.planes.at(0).heights.emplace(1, std::int16_t{37});
    body.planes.at(0).coverage = 1;
    body.planes.at(1).coverage = 0;
    body.markers_covered = false;
    steps.push_back({"a part of one region", partial, {}, false});
    steps.push_back({"all of it again", edited, "again"});
    return steps;
}

/// Publishes the worlds of each kind of patch and compares them after every step.
void check_steps(const std::vector<shape_step>& steps) {
    patched_world inline_world(KHAOZ_TILES_TRUSTED_LIVE), shared_world(KHAOZ_TILES_SHARED_LIVE);
    std::shared_ptr<const version> inline_before, shared_before;
    for (const auto& step : steps) {
        CAPTURE(step.name);
        for (auto* world : {&inline_world, &shared_world}) {
            world->clear();
            world->set_header(step.input.header);
            if (step.input.catalog)
                world->set_catalog(required_row(step.input.catalog));
            world->desc.all_residents = world->desc.has_order_cause = step.all_residents ? 1 : 0;
            for (const auto& body : step.input.residents)
                world->add(test::resident(body, step.canonical));
        }
        const auto inline_now = inline_world.publish(), shared_now = shared_world.publish();
        test::check_same_step(*inline_now, *shared_now, inline_before.get(), shared_before.get());
        CHECK(inline_world.info.generation == shared_world.info.generation);
        CHECK(inline_world.info.binding == shared_world.info.binding);
        CHECK(inline_world.info.selection == shared_world.info.selection);
        inline_before = inline_now;
        shared_before = shared_now;
    }
}

/// A patch of two regions with two planes each, of which a test breaks the last plane of the last region. That one has
/// heights, an underlay that is covered and unallocated, and settings outside its coverage.
struct breakable_patch {
    patched_world world{KHAOZ_TILES_SHARED_LIVE};
    /// One byte for each element, and a token that no longer lives.
    test::owned_layer bytes{std::span<const std::uint8_t>(std::vector<std::uint8_t>(8))};
    khaoz_worldstore_token stale{};
    test::owned_marker_block rows_of_markers;

    static test::region_draft body(region_coord region) {
        auto body = test::empty_region(region, 2);
        for (auto& plane : body.planes) {
            plane.heights.emplace(tiles_in_region, std::int16_t{25});
            plane.overlay_shape.emplace(tiles_in_region, std::uint8_t{1});
            plane.coverage = all_but_settings;
        }
        return body;
    }

    breakable_patch() {
        world.set_header(test::empty_world(2).header);
        for (const auto region : {home, east})
            world.add(test::resident(body(region)));
        test::owned_layer gone{std::span<const std::int16_t>(std::vector<std::int16_t>(tiles_in_region))};
        stale = gone.token;
        REQUIRE(gone.release() == KHAOZ_OK);
    }

    khaoz_tiles_patch_region& row() { return world.regions.back(); }
    khaoz_tiles_shared_plane& plane() { return world.shared.back().planes.back(); }
    khaoz_worldstore_token& token(std::size_t slot) { return std::span(plane().layers)[slot]; }
    void rows(const std::function<void(std::vector<wire_field>&)>& change) {
        auto& text = world.shared.back().rows;
        test::edit_rows(text, change);
        patched_world::set_rows(row(), text);
    }
    /// Puts the layers back into the rows.
    void inline_rows() {
        world.shared.back().rows = encode_region_rows(test::store_region(body(east)));
        patched_world::set_rows(row(), world.shared.back().rows);
    }
    void last_coverage(std::uint8_t coverage) {
        rows([&](auto& fields) {
            const auto last = std::find_if(fields.rbegin(), fields.rend(), [](const auto& f) { return f.id == 5; });
            last->bytes.back() = static_cast<char>(coverage);
        });
        plane().coverage = coverage;
    }
};

/// One region in two versions. Only its heights came in another buffer.
struct edited_home {
    patched_world world{KHAOZ_TILES_SHARED_LIVE};
    test::RetainedLease older;
    std::shared_ptr<const version> first, second;
    test::owned_layer raised{std::span<const std::int16_t>(std::vector<std::int16_t>(tiles_in_region, 99))};

    edited_home() {
        world.add(test::resident(ground(home)));
        first = world.publish();
        khaoz_worldstore_lease_info head{};
        REQUIRE(khaoz_worldstore_lease_current(world.owner.token, &head) == KHAOZ_OK);
        older.token = head.lease;
        std::span(world.shared.front().planes.front().layers)[0] = raised.token;
        second = world.publish();
    }
};

struct patch_fault {
    std::string_view name;
    std::function<void(breakable_patch&)> plant;
};

constexpr std::size_t heights_slot = 0, underlay_slot = 1, shape_slot = 3, settings_slot = 5;

std::vector<patch_fault> table_faults() {
    return {
        {"a coverage above six bits", [](auto& p) { p.last_coverage(0x7f); }},
        {"a presence outside the coverage",
         [](auto& p) {
             p.token(settings_slot) = p.bytes.token;
             p.plane().presence = static_cast<std::uint8_t>(p.plane().presence | 32U);
         }},
        {"a reserved byte", [](auto& p) { p.plane().reserved[5] = 1; }},
        {"a token for a layer that is not present", [](auto& p) { p.token(underlay_slot) = p.token(heights_slot); }},
        {"a token outside the coverage", [](auto& p) { p.token(settings_slot) = p.bytes.token; }},
        {"one byte in place of two", [](auto& p) { p.token(heights_slot) = p.bytes.token; }},
        {"two bytes in place of one", [](auto& p) { p.token(shape_slot) = p.token(heights_slot); }},
        {"a token of another kind", [](auto& p) { p.token(heights_slot) = p.world.owner.token; }},
        {"a token of rows in place of two bytes", [](auto& p) { p.token(heights_slot) = p.rows_of_markers.token; }},
        {"another coverage than the rows", [](auto& p) { p.plane().coverage = 0x1d; }},
        {"a plane less than the rows", [](auto& p) { --p.row().plane_count; }},
        {"a plane more than the rows",
         [](auto& p) {
             auto& planes = p.world.shared.back().planes;
             planes.push_back({});
             p.row().planes = planes.data();
             ++p.row().plane_count;
         }},
        {"no table",
         [](auto& p) {
             p.inline_rows();
             p.row().planes = nullptr;
             p.row().plane_count = 0;
         }},
        {"a count without a table",
         [](auto& p) {
             p.inline_rows();
             p.row().planes = nullptr;
         }},
        {"a table without a count", [](auto& p) { p.row().plane_count = 0; }},
        {"a reserved word", [](auto& p) { p.row().reserved2 = 1; }},
    };
}

std::vector<patch_fault> row_faults() {
    const auto field = [](std::vector<wire_field>& fields, std::uint32_t id) {
        return std::ranges::find(fields, id, &wire_field::id);
    };
    return {
        {"a trailing field", [](auto& p) { p.rows([](auto& fields) { fields.push_back(fields.back()); }); }},
        {"a doubled coverage",
         [=](auto& p) { p.rows([=](auto& fields) { fields.insert(field(fields, 5), *field(fields, 5)); }); }},
        {"a field less", [](auto& p) { p.rows([](auto& fields) { fields.pop_back(); }); }},
        {"a count that is not corrected", [](auto& p) { ++p.world.shared.back().rows.front(); }},
        {"the layers in the rows as well", [](auto& p) { p.inline_rows(); }},
        {"another region", [](auto& p) { p.rows([](auto& fields) { ++fields.at(0).bytes.at(10); }); }},
        {"a revision", [](auto& p) { p.rows([](auto& fields) { ++fields.at(2).bytes.at(10); }); }},
    };
}
} // namespace

TEST_SUITE("tiles_shared_patch") {
    TEST_CASE("ASharedPatchPublishesWhatAnInlineOnePublishes") {
        SUBCASE("a world that changes") { check_steps(shape_steps()); }
        SUBCASE("short layers") {
            const auto input = test::short_layer_world();
            check_steps({{"short", input, {}}, {"again", input, "short"}});
        }
        SUBCASE("every layer with a length of its own") {
            auto input = test::empty_world(2);
            input.residents = {odd_region(east), odd_region(home)};
            check_steps({{"odd", input, {}}});
        }
        SUBCASE("no layers") {
            auto input = test::empty_world(2);
            input.residents = {test::empty_region(home, 2)};
            check_steps({{"empty", input, "empty"}});
        }
    }

    TEST_CASE("ASharedPatchWithOneFaultPublishesNothing") {
        auto faults = table_faults();
        for (auto& fault : row_faults())
            faults.push_back(std::move(fault));
        {
            breakable_patch control;
            REQUIRE(control.world.publish()->generation() == 1);
        }
        for (const auto& fault : faults) {
            CAPTURE(fault.name);
            breakable_patch patch;
            const auto held = measure_blocks();
            fault.plant(patch);
            CHECK(patch.world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(patch.world.refusal.present == 0);
            CHECK(patch.world.info.generation == 0);
            CHECK(patch.world.current()->generation() == 0);
            CHECK((measure_blocks() == held));
        }
        for (const std::uint32_t presence : {14U, 25U})
            for (std::size_t slot = 0; slot < 3; ++slot) {
                CAPTURE(presence);
                CAPTURE(slot);
                patched_world world(KHAOZ_TILES_TRUSTED_LIVE);
                auto draft = ground(home);
                for (std::int32_t x : {1, 2, 3}) {
                    draft.objects.push_back(test::stored_object("oak", {x, 0, 0}));
                    draft.markers.push_back({std::string("gate"), x, 0, 0, std::nullopt});
                }
                world.add(test::resident(draft));
                const auto published = world.publish();
                test::RetainedLease retained;
                khaoz_worldstore_lease_info info{};
                REQUIRE(khaoz_worldstore_lease_current(world.owner.token, &info) == KHAOZ_OK);
                retained.token = info.lease;
                world.clear();
                auto& row = world.add(test::resident(draft));
                const void* original = row.rows;
                std::string damaged(static_cast<const char*>(original), row.row_bytes);
                test::edit_rows(damaged, [&](auto& fields) {
                    auto item = fields.begin();
                    for (std::size_t index = 0; index <= slot; ++index) {
                        item =
                            std::find_if(item, fields.end(), [&](const auto& field) { return field.id == presence; });
                        REQUIRE(item != fields.end());
                        if (index != slot)
                            ++item;
                    }
                    item->bytes.back() = '\0';
                    const auto after = std::find_if(item + 1, fields.end(), [&](const auto& field) {
                        return field.id == presence || (presence == 14U && field.id == 23U);
                    });
                    fields.erase(item + 1, after);
                });
                patched_world::set_rows(row, damaged);
                const auto held = measure_blocks();
                CHECK(world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK((world.refusal.present == 0 && world.current() == published));
                std::shared_ptr<const version> snapshot;
                REQUIRE(acquire_leased_version(retained.token, snapshot) == KHAOZ_OK);
                CHECK((snapshot == published && measure_blocks() == held));
            }
        for (const int tag : {0, 1, KHAOZ_TILES_SHARED_LIVE + 1}) {
            CAPTURE(tag);
            patched_world world(KHAOZ_TILES_TRUSTED_LIVE);
            world.add(test::resident(ground(home)));
            world.desc.tag = static_cast<std::uint8_t>(tag);
            CHECK(world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
        }
    }

    TEST_CASE("OnlyAnUpsertOfASharedPatchHasATable") {
        const auto lone_plane = [] {
            khaoz_tiles_shared_plane plane{};
            plane.coverage = region_plane::full;
            return plane;
        }();
        for (const auto tag : {KHAOZ_TILES_TRUSTED_LIVE, KHAOZ_TILES_SHARED_LIVE})
            for (const auto action : {KHAOZ_TILES_KEEP, KHAOZ_TILES_REMOVE, KHAOZ_TILES_UPSERT, KHAOZ_TILES_RETAIN}) {
                if (tag == KHAOZ_TILES_SHARED_LIVE && action == KHAOZ_TILES_UPSERT)
                    continue;
                CAPTURE(tag);
                CAPTURE(action);
                patched_world world(tag);
                world.add(test::resident(ground(home)));
                const auto base = world.publish()->generation();
                world.clear();
                // A region that is not resident can be named and kept, and the other one can stay, go or come again.
                const bool kept = action == KHAOZ_TILES_KEEP;
                if (kept)
                    world.add({home, KHAOZ_TILES_RETAIN});
                test::region_row row{kept ? east : home, action};
                if (action == KHAOZ_TILES_UPSERT)
                    row.body = ground(home);
                auto& sent = world.add(row);
                sent.planes = &lone_plane;
                sent.plane_count = 1;
                CHECK(world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(world.current()->generation() == base);
                sent.planes = nullptr;
                sent.plane_count = 0;
                CHECK(world.send() == KHAOZ_OK);
                CHECK(world.refusal.present == 0);
            }
    }

    TEST_CASE("ASharedRegionFitsTheRowsOfAnInlineOne") {
        constexpr std::int32_t planes = 256;
        auto body = test::empty_region(home, planes);
        for (auto& plane : body.planes)
            plane.coverage = 32;
        const auto send = [&](std::size_t length) {
            patched_world world(KHAOZ_TILES_SHARED_LIVE);
            world.set_header(test::empty_world(planes).header);
            world.add(test::resident(body));
            const test::owned_layer settings{std::span<const std::uint8_t>(std::vector<std::uint8_t>(length))};
            for (auto& plane : world.shared.front().planes) {
                plane.presence = plane.coverage;
                std::span(plane.layers)[settings_slot] = settings.token;
            }
            return world.send();
        };
        // The rows of the empty body already have the header of each layer.
        const auto longest =
            (std::numeric_limits<std::uint32_t>::max() - encode_region_rows(test::store_region(body)).size()) / planes;
        CHECK(send(longest) == KHAOZ_OK);
        CHECK(send(longest + 1) == KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("ATokenThatDoesNotLiveIsAStaleHandle") {
        for (const bool zero : {false, true}) {
            CAPTURE(zero);
            breakable_patch patch;
            patch.token(heights_slot) = zero ? 0 : patch.stale;
            const auto held = measure_blocks();
            CHECK(patch.world.send() == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(patch.world.refusal.present == 0);
            CHECK(patch.world.current()->generation() == 0);
            CHECK((measure_blocks() == held));
        }
    }

    TEST_CASE("AnInvalidPatchIsInvalidEvenWithAStaleToken") {
        const auto stale_first = [](breakable_patch& patch) {
            std::span(patch.world.shared.front().planes.front().layers)[heights_slot] = patch.stale;
        };
        const std::vector<patch_fault> faults{
            {"behind it in the last table", [](auto& p) { p.token(heights_slot) = p.bytes.token; }},
            {"in the rows of another region", [](auto& p) { p.rows([](auto& fields) { fields.pop_back(); }); }},
            {"in the header", [](auto& p) { --p.world.desc.header_bytes; }},
        };
        for (const auto& fault : faults) {
            CAPTURE(fault.name);
            breakable_patch patch;
            stale_first(patch);
            fault.plant(patch);
            CHECK(patch.world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        {
            // In front of the stale token of the same table.
            breakable_patch patch;
            patch.token(heights_slot) = patch.bytes.token;
            patch.token(shape_slot) = patch.stale;
            CHECK(patch.world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        // Another base is refused before the patch is read, as it always was.
        breakable_patch patch;
        stale_first(patch);
        patch.world.desc.expected_base = patch.world.desc.lineage = 7;
        CHECK(patch.world.send() == KHAOZ_OK);
        CHECK(patch.world.refusal.reason == KHAOZ_TILES_WRONG_LINEAGE);
    }

    TEST_CASE("LayersInTheSameBuffersAreNotRead") {
        patched_world world(KHAOZ_TILES_SHARED_LIVE);
        world.add(test::resident(ground(home)));
        const auto first = world.publish();
        const auto compared = value_comparisons();
        CHECK(world.publish()->generation() == first->generation());
        CHECK(value_comparisons() == compared);

        // Equal values in one new buffer still count as unchanged, and only that layer is read.
        const auto& heights = required_row(ground_of(*first, home).heights);
        const test::owned_layer equal(std::span(heights.data(), heights.size()));
        std::span(world.shared.front().planes.front().layers)[heights_slot] = equal.token;
        CHECK(world.publish()->generation() == first->generation());
        CHECK(value_comparisons() == compared + 1);
        CHECK(required_row(ground_of(*world.current(), home).heights).data() == heights.data());
    }

    TEST_CASE("TwoVersionsShareTheLayersThatKeepTheirToken") {
        const auto start = measure_blocks();
        {
            const edited_home edited;
            const auto &before = ground_of(*edited.first, home), &after = ground_of(*edited.second, home);
            CHECK(required_row(before.underlay).data() == required_row(after.underlay).data());
            CHECK(required_row(before.settings).data() == required_row(after.settings).data());
            CHECK((required_row(before.heights).at(7) == 25 && required_row(after.heights).at(7) == 99));
            // Four tokens, and three layers in each of two bodies.
            CHECK((measure_blocks() ==
                   plus(start, ground_layers + 1, ground_bytes + heights_bytes, 4 + 2 * ground_layers)));
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("ALeaseOnAnOlderVersionKeepsItsLayersAfterTheNewerOne") {
        const auto start = measure_blocks();
        {
            test::RetainedLease lease;
            {
                edited_home edited;
                lease.token = std::exchange(edited.older.token, 0);
            }
            CHECK((measure_blocks() == plus(start, ground_layers, ground_bytes, ground_layers)));
            std::shared_ptr<const version> older;
            REQUIRE(acquire_leased_version(lease.token, older) == KHAOZ_OK);
            const auto& heights = required_row(ground_of(*older, home).heights);
            CHECK(std::ranges::count(heights, 25) == static_cast<std::ptrdiff_t>(tiles_in_region));
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("APatchThatPublishesNothingLeavesNoHolder") {
        const auto start = measure_blocks();
        {
            patched_world world(KHAOZ_TILES_SHARED_LIVE);
            world.add(test::resident(ground(home)));
            world.add(test::resident(ground(east)));
            const auto base = world.publish()->generation();
            world.clear();
            const auto published = measure_blocks();
            world.add(test::resident(ground(east, 99)));
            const auto held = measure_blocks();
            CHECK((held == plus(published, ground_layers, ground_bytes, ground_layers)));
            const auto left_alone = [&] {
                CHECK((measure_blocks() == held));
                CHECK(world.current()->generation() == base);
            };
            SUBCASE("refused, because a resident is missing") {
                CHECK(world.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
                left_alone();
            }
            world.add({home, KHAOZ_TILES_RETAIN});
            SUBCASE("refused after one body was staged") {
                auto header = test::empty_world().header;
                header.regions.emplace().emplace_back(manifest_region{home.rx, home.rz, std::string("AbC")});
                world.set_header(header);
                CHECK(world.send() == KHAOZ_OK);
                CHECK(world.refusal.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                left_alone();
            }
            SUBCASE("failed at each of its allocations") {
                std::size_t failures = 0;
                for (;; ++failures) {
                    CAPTURE(failures);
                    test::fail_allocation_after(failures);
                    const auto status = world.send();
                    if (test::allocation_failure_pending())
                        break;
                    REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
                    REQUIRE((measure_blocks() == held));
                    REQUIRE(world.current()->generation() == base);
                }
                CHECK(failures > ground_layers);
                CHECK(world.info.generation == base + 1);
                // The three layers of the replaced body went, and the new one shares the tokens.
                CHECK((measure_blocks() == plus(published, 0, 0, ground_layers)));
                // No allocation met the last failure, so another patch has to.
                test::fail_allocation_after(0);
                CHECK(world.send() == KHAOZ_ERROR_OUT_OF_MEMORY);
                CHECK_FALSE(test::allocation_failure_pending());
            }
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("ADocumentCanEndBeforeItsTokens") {
        const auto start = measure_blocks();
        {
            patched_world world(KHAOZ_TILES_SHARED_LIVE);
            world.add(test::resident(ground(home)));
            static_cast<void>(world.publish());
            REQUIRE(khaoz_worldstore_destroy_document(world.owner.token) == KHAOZ_OK);
            CHECK((measure_blocks() == plus(start, ground_layers, ground_bytes, ground_layers)));
            CHECK(world.send() == KHAOZ_ERROR_STALE_HANDLE);
            CHECK((measure_blocks() == plus(start, ground_layers, ground_bytes, ground_layers)));
            for (auto& layer : world.shared.front().layers)
                CHECK(layer.release() == KHAOZ_OK);
            CHECK((measure_blocks() == start));
        }
    }

    TEST_CASE("TokensReleasedBesideAPatchLeaveItWholeOrRefused") {
        const auto start = measure_blocks();
        {
            patched_world world(KHAOZ_TILES_SHARED_LIVE);
            for (std::int32_t rx = 0; rx < 8; ++rx)
                world.add(test::resident(ground({rx, 0})));
            std::latch begin{2};
            std::jthread finalizer([&] {
                begin.arrive_and_wait();
                for (auto& region : world.shared)
                    for (auto& layer : region.layers)
                        static_cast<void>(layer.release());
            });
            begin.arrive_and_wait();
            const auto status = world.send();
            finalizer.join();
            REQUIRE((status == KHAOZ_OK || status == KHAOZ_ERROR_STALE_HANDLE));
            const std::size_t regions = status == KHAOZ_OK ? 8 : 0;
            CHECK((measure_blocks() ==
                   plus(start, regions * ground_layers, regions * ground_bytes, regions * ground_layers)));
            const auto snapshot = world.current();
            for (std::size_t rx = 0; rx < regions; ++rx)
                CHECK(std::ranges::count(required_row(ground_of(*snapshot, {static_cast<std::int32_t>(rx), 0}).heights),
                                         25) == static_cast<std::ptrdiff_t>(tiles_in_region));
        }
        CHECK((measure_blocks() == start));
    }
}
