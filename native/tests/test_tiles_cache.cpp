#include "khaoz/worlddata/tiles_read.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_channel_edits.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_edits.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "tiles_request_cases.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/channel_cache.hpp"
#include "worlddata/tiles/channel_inputs.hpp"
#include "worlddata/tiles/cover_channel.hpp"
#include "worlddata/tiles/region_request.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <latch>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <thread>
#include <tuple>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace channels = khaoz::test::channels;
namespace requests = khaoz::test::requests;
using channels::admitted_description;
using channels::admitted_products;
using channels::digests_of;
using channels::every_channel;
using channels::generations_of;
using channels::handles_of;
using channels::home;
using channels::request_of;
using requests::east;
using requests::wrapped;
using refused = region_read_refusal_reason;

constexpr region_coord north{0, 1};
constexpr std::uint32_t catalog_channels = tile_channel::Materials | tile_channel::Archetypes;

/// Region (0, 0) comes first.
test::product_input keyed_world() { return channels::keyed_world({home, east, north, wrapped}); }

/// The same reads through a cache that has seen every version before and through an empty one.
class cache_comparison {
  public:
    /// Asks for the regions whose rows the edits move.
    explicit cache_comparison(const channels::edit_script& script) {
        for (const auto& edit : script.edits)
            for (const auto& at : edit.moves)
                if (std::ranges::find(regions_, at.region) == regions_.end())
                    regions_.push_back(at.region);
    }

    void compare(const version_lease& snapshot, const khaoz_tiles_read_context& context) {
        const khaoz::fp::FpScope scope;
        const channels::row_source from(scope, *snapshot);
        tile_product_cache fresh;
        std::string wrong;
        for (const auto region : regions_)
            for (std::int32_t plane = 0; plane < from.view.geometry.plane_count; ++plane) {
                const auto request = request_of(context, region, plane, every_channel);
                region_generations asked{};
                region_read_refusal refusal{};
                REQUIRE(read_region_generations(snapshot, request, asked, refusal) == KHAOZ_OK);
                const auto kept = admitted_products(warm_, snapshot, request);
                const auto rows = digests_of(kept), built = digests_of(admitted_products(fresh, snapshot, request));
                const auto stamps = generations_of(kept), expected = generations_of(asked);
                auto& last = last_[{region.rx, region.rz, plane}];
                const auto handles = handles_of(kept), before = handles_of(last);
                const auto earlier = generations_of(last);
                for (std::size_t slot = 0; slot < rows.size(); ++slot) {
                    const bool reused = handles.at(slot) == before.at(slot);
                    if (wrong.empty() && (rows.at(slot) != built.at(slot) || stamps.at(slot) != expected.at(slot) ||
                                          reused != (stamps.at(slot) == earlier.at(slot))))
                        wrong = "channel " + std::to_string(channels::region_channels.at(slot)) + " of region " +
                                std::to_string(region.rx) + " " + std::to_string(region.rz) + ", plane " +
                                std::to_string(plane);
                }
                last = kept;
            }
        for (const auto region : regions_)
            for (const auto channel : channels::cover_channels)
                compare_cover(from, snapshot, request_of(context, region, 0, channel), wrong);
        CHECK(wrong == "");
        const auto described = admitted_description(warm_, snapshot, context.expected_lineage);
        CHECK(channels::digest_of(*described) == channels::rows_of(from, {channels::description}));
    }

  private:
    /// The public reads refuse these channels, so this one looks into a cache of their own.
    void compare_cover(const channels::row_source& from, const version_lease& snapshot,
                       const region_read_request& request, std::string& wrong) {
        region_read_refusal refusal{};
        REQUIRE(check_cover_request(from.scope, snapshot, request, refusal) == KHAOZ_OK);
        REQUIRE(warm_cover_.bind_lineage(*snapshot));
        const auto generation = channel_generation(from.scope, *snapshot, request, request.mask);
        const auto build = [&](const version&, std::uint64_t stamp) {
            product_outcome outcome;
            return build_cover_channel(from.scope, from.view, stamp, request.region,
                                       request.mask == tile_channel::Cover, outcome);
        };
        std::shared_ptr<const cover_channel> kept;
        REQUIRE(warm_cover_.find_or_build<cover_channel>(cache_key(request.mask, request.region), generation, *snapshot,
                                                         build, kept) == KHAOZ_OK);
        auto& last = last_cover_[{request.mask, request.region.rx, request.region.rz}];
        const bool same_stamp = last && last->generation == generation;
        if (wrong.empty() && (channels::digest_of(*kept) != channels::digest_of(*build(*snapshot, generation)) ||
                              kept->generation != generation || (kept == last) != same_stamp))
            wrong = "channel " + std::to_string(request.mask) + " of region " + std::to_string(request.region.rx) +
                    " " + std::to_string(request.region.rz);
        last = kept;
    }

    std::vector<region_coord> regions_;
    tile_product_cache warm_;
    channel_cache warm_cover_;
    std::map<std::tuple<std::uint32_t, std::int32_t, std::int32_t>, std::shared_ptr<const cover_channel>> last_cover_;
    std::map<std::tuple<std::int32_t, std::int32_t, std::int32_t>, tile_region_products> last_;
};

void replay(const channels::edit_script& script) {
    CAPTURE(script.name);
    test::product_document document;
    cache_comparison caches(script);
    auto world = script.world;
    const auto publish = [&] {
        const auto publication = document.publish(world);
        caches.compare(version_lease(publication.snapshot), publication.context);
    };
    publish();
    for (const auto& edit : script.edits) {
        CAPTURE(edit.name);
        edit.change(world);
        world.same_catalog = !edit.selects_catalog;
        publish();
    }
}

/// Two versions that differ in the ground of the east region and in the residents.
struct two_versions {
    test::product_document document;
    test::product_input world = keyed_world();
    test::product_publication first = document.publish(world), second = publish_change();

  private:
    test::product_publication publish_change() {
        channels::raise(east, 5, 900)(world);
        world.residents.erase(world.residents.begin());
        world.same_catalog = true;
        return document.publish(world);
    }
};

/// `read` gives one product of a publication.
template <class Read> void keeps_the_newest(const two_versions& versions, Read read) {
    {
        tile_product_cache cache;
        auto old = read(cache, versions.first);
        const auto rows = channels::digest_of(*old), generation = old->generation;
        auto newest = read(cache, versions.second);
        REQUIRE(newest->generation > generation);
        CHECK((read(cache, versions.first) == old));

        const std::weak_ptr newer(newest), older(old);
        newest.reset();
        old.reset();
        CHECK_FALSE(newer.expired());
        CHECK(older.expired());

        auto again = read(cache, versions.first);
        CHECK(again->generation == generation);
        CHECK(channels::digest_of(*again) == rows);
        const std::weak_ptr rebuilt(again);
        again.reset();
        CHECK(rebuilt.expired());
        CHECK((read(cache, versions.second) == newer.lock()));
    }
    tile_product_cache cache;
    std::latch start(2);
    decltype(read(cache, versions.first)) old, newest;
    std::jthread other([&] {
        start.arrive_and_wait();
        old = read(cache, versions.first);
    });
    start.arrive_and_wait();
    newest = read(cache, versions.second);
    other.join();
    REQUIRE((old && newest));
    CHECK(old->generation < newest->generation);
    const std::weak_ptr newer(newest), older(old);
    newest.reset();
    old.reset();
    CHECK_FALSE(newer.expired());
    CHECK(older.expired());
}

bool is_empty(const tile_region_products& products) {
    return handles_of(products) == channels::slot_values<std::shared_ptr<const void>>{};
}

void check_record(const region_read_refusal& refusal, const region_read_request& request, refused reason,
                  std::optional<block_key> key) {
    const bool admitted = reason == refused::None;
    const auto expected = admitted ? region_read_request{} : request;
    CHECK((refusal.reason == reason));
    CHECK(refusal.has_key == key.has_value());
    CHECK((refusal.offending_key == key.value_or(block_key{})));
    CHECK((refusal.request.region == expected.region));
    CHECK(refusal.request.plane == expected.plane);
    CHECK(refusal.request.mask == expected.mask);
    CHECK(refusal.request.expected_lineage == expected.expected_lineage);
    CHECK(refusal.request.expected_binding == expected.expected_binding);
}

/// Outputs of an earlier read, which every other one has to clear.
struct old_answers {
    tile_region_products products;
    std::shared_ptr<const world_description> described;
    region_read_refusal refusal{{}, refused::ReentrantRead, true, tile_key(map_kind)};
};

/// Asks for the products, the generations and the world description, each with the answer from the list.
void check_reads(tile_product_cache& cache, const version_lease& snapshot, const region_read_request& request,
                 const requests::region_request& asked, const old_answers& old) {
    const auto status = asked.reason == refused::None ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
    auto products = old.products;
    auto refusal = old.refusal;
    CHECK(read_region_products(cache, snapshot, request, products, refusal) == status);
    check_record(refusal, request, asked.reason, asked.key);
    for (std::size_t slot = 0; slot < channels::region_channels.size(); ++slot) {
        CAPTURE(channels::region_channels.at(slot));
        CHECK((handles_of(products).at(slot) != nullptr) ==
              (status == KHAOZ_OK && (request.mask & channels::region_channels.at(slot)) != 0));
    }

    region_generations stamps{};
    refusal = old.refusal;
    CHECK(read_region_generations(snapshot, request, stamps, refusal) == status);
    check_record(refusal, request, asked.reason, asked.key);
    CHECK(generations_of(products) == generations_of(stamps));

    // The mask comes first for a region. A description has none.
    if (asked.reason == refused::InvalidMask)
        return;
    const bool whole_version = asked.reason == refused::WrongFamily || asked.reason == refused::WrongLineage ||
                               asked.reason == refused::IncompleteCoverage;
    auto described = old.described;
    refusal = old.refusal;
    region_read_request about{};
    about.expected_lineage = request.expected_lineage;
    CHECK(read_world_description(cache, snapshot, request.expected_lineage, described, refusal) ==
          (whole_version ? KHAOZ_ERROR_INVALID_ARGUMENT : KHAOZ_OK));
    check_record(refusal, about, whole_version ? asked.reason : refused::None,
                 whole_version ? asked.key : std::nullopt);
    CHECK((described != nullptr) == !whole_version);
}

} // namespace

TEST_SUITE("tiles_cache") {
    TEST_CASE("EveryChannelCarriesTheGenerationItWasAskedFor") {
        test::product_document document;
        const auto world = document.publish(keyed_world());
        const version_lease snapshot(world.snapshot);
        const khaoz::fp::FpScope scope;
        const channels::row_source from(scope, *snapshot);
        tile_product_cache cache;
        std::map<std::tuple<std::int32_t, std::int32_t, std::int32_t>, tile_region_products> built;
        for (const bool warm : {false, true})
            for (const auto region : from.view.order)
                for (const std::int32_t plane : {0, 1}) {
                    CAPTURE(warm);
                    CAPTURE(region.rx);
                    CAPTURE(region.rz);
                    CAPTURE(plane);
                    const auto read =
                        admitted_products(cache, snapshot, request_of(world.context, region, plane, every_channel));
                    channels::slot_values<std::uint64_t> expected{};
                    for (std::size_t slot = 0; slot < expected.size(); ++slot)
                        expected.at(slot) =
                            channels::rows_of(from, {channels::region_channels.at(slot), region, plane});
                    CHECK(digests_of(read) == expected);
                    auto& first = built[{region.rx, region.rz, plane}];
                    if (warm)
                        CHECK((handles_of(read) == handles_of(first)));
                    first = read;
                }
        // Two products with the same rows would hide a wrong key.
        for (const auto region : from.view.order) {
            const auto lower = digests_of(built[{region.rx, region.rz, 0}]),
                       upper = digests_of(built[{region.rx, region.rz, 1}]);
            for (std::size_t slot = 0; slot < lower.size(); ++slot)
                CHECK((lower.at(slot) == upper.at(slot)) ==
                      ((channels::region_channels.at(slot) & catalog_channels) != 0));
        }
        CHECK(channels::digest_of(*built[{home.rx, home.rz, 0}].objects) !=
              channels::digest_of(*built[{wrapped.rx, wrapped.rz, 0}].objects));

        const auto whole = admitted_products(cache, snapshot, request_of(world.context, north, 1, every_channel));
        for (std::uint32_t mask = 1; mask <= every_channel; ++mask) {
            CAPTURE(mask);
            const auto request = request_of(world.context, north, 1, mask);
            region_generations asked{};
            region_read_refusal refusal{};
            REQUIRE(read_region_generations(snapshot, request, asked, refusal) == KHAOZ_OK);
            const auto read = admitted_products(cache, snapshot, request);
            CHECK(generations_of(read) == generations_of(asked));
            auto expected = handles_of(whole);
            for (std::size_t slot = 0; slot < expected.size(); ++slot)
                if ((mask & channels::region_channels.at(slot)) == 0)
                    expected.at(slot) = nullptr;
            CHECK((handles_of(read) == expected));
        }
    }

    TEST_CASE("AWarmCacheAnswersLikeAFreshOne") {
        for (const auto& script : channels::all_edit_scripts())
            replay(script);
    }

    TEST_CASE("TheCatalogChannelsAreOneProduct") {
        test::product_document document;
        auto world = keyed_world();
        const auto first = document.publish(world);
        channels::catalog_of(world).materials.front().texture = std::string("soil.png");
        const auto second = document.publish(world);
        const version_lease before(first.snapshot), after(second.snapshot);
        tile_product_cache cache;
        const auto read = [&](const test::product_publication& from, const version_lease& snapshot, region_coord region,
                              std::int32_t plane) {
            return admitted_products(cache, snapshot, request_of(from.context, region, plane, catalog_channels));
        };
        const auto old = read(first, before, home, 0);
        CHECK((handles_of(read(first, before, north, 1)) == handles_of(old)));

        const auto selected = read(second, after, wrapped, 1);
        CHECK(selected.materials->generation == second.snapshot->generation());
        CHECK(selected.archetypes->generation == second.snapshot->generation());
        CHECK((read(second, after, home, 0).materials == selected.materials));
        CHECK((handles_of(read(first, before, east, 0)) == handles_of(old)));

        // Either binding, although no such region or plane exists.
        cache.retire({9, 9}, 5, tile_channel::Materials);
        const auto old_again = read(first, before, home, 0), selected_again = read(second, after, home, 0);
        CHECK((old_again.materials != old.materials));
        CHECK((selected_again.materials != selected.materials));
        CHECK((old_again.archetypes == old.archetypes));
        CHECK((selected_again.archetypes == selected.archetypes));
    }

    TEST_CASE("AnOlderVersionReadLaterKeepsTheNewerProduct") {
        const two_versions versions;
        SUBCASE("of a channel") {
            keeps_the_newest(versions, [](tile_product_cache& cache, const test::product_publication& from) {
                tile_region_products read;
                region_read_refusal refusal{};
                CHECK(read_region_products(cache, version_lease(from.snapshot),
                                           request_of(from.context, east, 0, tile_channel::Height), read,
                                           refusal) == KHAOZ_OK);
                return read.height;
            });
        }
        SUBCASE("of the world description") {
            keeps_the_newest(versions, [](tile_product_cache& cache, const test::product_publication& from) {
                std::shared_ptr<const world_description> read;
                region_read_refusal refusal{};
                CHECK(read_world_description(cache, version_lease(from.snapshot), from.context.expected_lineage, read,
                                             refusal) == KHAOZ_OK);
                return read;
            });
        }
    }

    TEST_CASE("RowsOutliveTheDocument") {
        std::weak_ptr<const version> snapshot;
        tile_region_products read;
        std::shared_ptr<const world_description> described;
        channels::slot_values<std::uint64_t> rows{};
        {
            test::product_document document;
            const auto world = document.publish(keyed_world());
            snapshot = world.snapshot;
            const version_lease lease(world.snapshot);
            tile_product_cache cache;
            read = admitted_products(cache, lease, request_of(world.context, home, 1, every_channel));
            described = admitted_description(cache, lease, world.context.expected_lineage);
            rows = digests_of(read);
        }
        CHECK(snapshot.expired());
        CHECK(digests_of(read) == rows);
        CHECK(described->resident.size() == 4);
        CHECK((described->resident.front() == home));
    }

    TEST_CASE("BothReadsRefuseAlike") {
        for (const auto& world : requests::request_worlds()) {
            CAPTURE(world.name);
            test::product_document document;
            const auto before = document.publish(requests::asked_world());
            const version_lease earlier(before.snapshot);
            tile_product_cache warm;
            const auto read_before = [&] {
                std::vector<tile_region_products> read;
                for (const auto region : {requests::home, requests::west, requests::east, requests::far_east})
                    for (const std::int32_t plane : {0, 1})
                        read.push_back(
                            admitted_products(warm, earlier, request_of(before.context, region, plane, every_channel)));
                return read;
            };
            const auto kept = read_before();
            const old_answers old{kept.front(), admitted_description(warm, earlier, before.context.expected_lineage)};

            const auto publication = document.publish(world.input);
            version_lease snapshot(publication.snapshot);
            if (world.draft) {
                std::shared_ptr<khaoz::worlddata::document> writer;
                REQUIRE(acquire_document(document.token(), writer) == KHAOZ_OK);
                world.draft(*writer);
                snapshot = writer->publish();
            }
            for (std::size_t index = 0; index < world.requests.size(); ++index) {
                CAPTURE(index);
                const auto& asked = world.requests[index];
                auto request = request_of(publication.context, asked.region, asked.plane, asked.mask);
                request.expected_lineage += asked.other_lineage ? 1 : 0;
                request.expected_binding += asked.other_binding ? 1 : 0;
                tile_product_cache cold;
                check_reads(cold, snapshot, request, asked, old);
                check_reads(warm, snapshot, request, asked, old);
            }
            const auto still = read_before();
            for (std::size_t index = 0; index < kept.size(); ++index)
                CHECK((handles_of(still[index]) == handles_of(kept[index])));
        }
    }

    TEST_CASE("ACacheServesTheFirstDocumentThatIsAdmitted") {
        test::product_document owner, stranger;
        const auto world = owner.publish(keyed_world()), other = stranger.publish(keyed_world());
        const version_lease own(world.snapshot), foreign(other.snapshot);
        const auto request = request_of(world.context, home, 0, every_channel),
                   foreign_request = request_of(other.context, home, 0, every_channel);
        const auto lineage = world.context.expected_lineage, foreign_lineage = other.context.expected_lineage;
        tile_product_cache source;
        const old_answers old{admitted_products(source, own, request), admitted_description(source, own, lineage)};
        const auto check_both = [&](tile_product_cache& cache, const version_lease& snapshot,
                                    const region_read_request& asked, khaoz_status expected, refused reason) {
            auto read = old.products;
            auto described = old.described;
            auto refusal = old.refusal;
            CHECK(read_region_products(cache, snapshot, asked, read, refusal) == expected);
            CHECK((refusal.reason == reason));
            CHECK_FALSE(refusal.has_key);
            CHECK(is_empty(read));
            refusal = old.refusal;
            CHECK(read_world_description(cache, snapshot, asked.expected_lineage, described, refusal) == expected);
            CHECK((refusal.reason == reason));
            CHECK_FALSE(refusal.has_key);
            CHECK((described == nullptr));
        };
        auto wrong = foreign_request;
        ++wrong.expected_lineage;

        for (const bool description_first : {false, true}) {
            CAPTURE(description_first);
            tile_product_cache cache;
            check_both(cache, foreign, wrong, KHAOZ_ERROR_INVALID_ARGUMENT, refused::WrongLineage);
            check_both(cache, {}, request, KHAOZ_ERROR_STALE_HANDLE, refused::None);
            if (description_first)
                static_cast<void>(admitted_description(cache, own, lineage));
            const auto read = admitted_products(cache, own, request);
            check_both(cache, foreign, foreign_request, KHAOZ_ERROR_WRONG_OWNER, refused::None);
            check_both(cache, foreign, wrong, KHAOZ_ERROR_INVALID_ARGUMENT, refused::WrongLineage);
            CHECK((handles_of(admitted_products(cache, own, request)) == handles_of(read)));
        }
        tile_product_cache described_only;
        static_cast<void>(admitted_description(described_only, foreign, foreign_lineage));
        check_both(described_only, own, request, KHAOZ_ERROR_WRONG_OWNER, refused::None);
    }

    TEST_CASE("RetireDropsOnlyWhatItNames") {
        constexpr std::uint32_t unknown_bits = ~every_channel;
        test::product_document document;
        const auto world = document.publish(keyed_world());
        const version_lease snapshot(world.snapshot);
        tile_product_cache cache;
        const std::weak_ptr described(admitted_description(cache, snapshot, world.context.expected_lineage));
        const std::array<std::pair<region_coord, std::int32_t>, 4> places{
            {{home, 0}, {home, 1}, {east, 0}, {wrapped, 0}}};
        for (std::size_t dropped = 0; dropped < channels::region_channels.size(); ++dropped) {
            const auto channel = channels::region_channels.at(dropped);
            CAPTURE(channel);
            std::vector<std::pair<std::size_t, std::weak_ptr<const void>>> kept, gone;
            for (const auto& [region, plane] : places) {
                const auto handles = handles_of(
                    admitted_products(cache, snapshot, request_of(world.context, region, plane, every_channel)));
                const bool named = (region == home && plane == 0) || (channel & catalog_channels) != 0;
                for (std::size_t slot = 0; slot < handles.size(); ++slot)
                    (named && slot == dropped ? gone : kept).emplace_back(slot, handles.at(slot));
            }
            cache.retire(home, 0, channel | unknown_bits);
            for (const auto& [slot, product] : kept) {
                CAPTURE(slot);
                CHECK_FALSE(product.expired());
            }
            for (const auto& [slot, product] : gone)
                CHECK(product.expired());
        }
        CHECK_FALSE(described.expired());

        // A held handle keeps its rows, and the next read builds them again.
        const auto request = request_of(world.context, home, 0, every_channel);
        const auto held = admitted_products(cache, snapshot, request);
        const auto rows = digests_of(held);
        cache.retire(home, 0, every_channel);
        const auto again = admitted_products(cache, snapshot, request);
        CHECK(digests_of(held) == rows);
        CHECK(digests_of(again) == rows);
        CHECK(generations_of(again) == generations_of(held));
        for (std::size_t slot = 0; slot < rows.size(); ++slot)
            CHECK((handles_of(again).at(slot) != handles_of(held).at(slot)));
    }
}
