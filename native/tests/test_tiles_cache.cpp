#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_patch_product_fixture.hpp"

#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_channel_edits.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_edits.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "tiles_request_cases.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/admission.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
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
using channels::admitted_interiors;
using channels::admitted_products;
using channels::catalog_channels;
using channels::cover_channels;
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
        CHECK(wrong == "");
        const auto described = admitted_description(warm_, snapshot, context.expected_lineage);
        CHECK(channels::digest_of(*described) == channels::rows_of(from, {channels::description}));
        const auto interiors = admitted_interiors(warm_, snapshot, context);
        CHECK(channels::digest_of(*interiors) == channels::rows_of(from, {channels::interiors}));
        CHECK(interiors->generation == channels::admitted_interiors_generation(snapshot, context));
        CHECK((interiors == last_interiors_) ==
              (last_interiors_ && last_interiors_->generation == interiors->generation));
        last_interiors_ = interiors;
    }

  private:
    std::vector<region_coord> regions_;
    tile_product_cache warm_;
    std::shared_ptr<const world_interiors> last_interiors_;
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
    std::shared_ptr<const world_interiors> interiors;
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
    // Missing foliage refuses the Cover bits alone.
    const bool whole_version = asked.reason == refused::WrongFamily || asked.reason == refused::WrongLineage ||
                               (asked.reason == refused::IncompleteCoverage && asked.key != requests::foliage_block);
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

/// Asks for the interiors and their generation, each with the answer from the list.
void check_interiors(tile_product_cache& cache, const version_lease& snapshot, const world_read_request& request,
                     const requests::interiors_request& asked, const old_answers& old) {
    const auto status = asked.reason == refused::None ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
    region_read_request named{};
    named.expected_lineage = request.expected_lineage;
    named.expected_binding = request.expected_binding;
    auto interiors = old.interiors;
    auto refusal = old.refusal;
    CHECK(read_world_interiors(cache, snapshot, request, interiors, refusal) == status);
    check_record(refusal, named, asked.reason, asked.key);
    CHECK((interiors != nullptr) == (status == KHAOZ_OK));

    std::uint64_t stamp = 1;
    refusal = old.refusal;
    CHECK(read_world_interiors_generation(snapshot, request, stamp, refusal) == status);
    check_record(refusal, named, asked.reason, asked.key);
    CHECK((stamp != 0) == (status == KHAOZ_OK));
    CHECK(stamp == (interiors ? interiors->generation : 0));
}

/// The version after the change by hand, if there is one.
version_lease drafted(khaoz_worldstore_token document, const test::product_publication& publication,
                      const std::function<void(khaoz::worlddata::document&)>& draft) {
    if (!draft)
        return version_lease(publication.snapshot);
    std::shared_ptr<khaoz::worlddata::document> writer;
    REQUIRE(acquire_document(document, writer) == KHAOZ_OK);
    draft(*writer);
    return writer->publish();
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
                    CHECK((read.cover != read.cover_flat));
                    if (plane == 1) {
                        const auto& below = built[{region.rx, region.rz, 0}];
                        CHECK((read.cover == below.cover));
                        CHECK((read.cover_flat == below.cover_flat));
                    }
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
                      ((channels::region_channels.at(slot) & (catalog_channels | cover_channels)) != 0));
            CHECK(channels::digest_of(*built[{region.rx, region.rz, 0}].cover) !=
                  channels::digest_of(*built[{region.rx, region.rz, 0}].cover_flat));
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
        SUBCASE("of a batch") {
            keeps_the_newest(versions, [](tile_product_cache& cache, const test::product_publication& from) {
                tile_region_products read;
                region_read_refusal refusal{};
                CHECK(read_region_products(cache, version_lease(from.snapshot),
                                           request_of(from.context, east, 0, tile_channel::Cover), read,
                                           refusal) == KHAOZ_OK);
                return read.cover;
            });
        }
        SUBCASE("of the interiors") {
            keeps_the_newest(versions, [](tile_product_cache& cache, const test::product_publication& from) {
                std::shared_ptr<const world_interiors> read;
                region_read_refusal refusal{};
                CHECK(read_world_interiors(cache, version_lease(from.snapshot),
                                           channels::world_request_of(from.context), read, refusal) == KHAOZ_OK);
                return read;
            });
        }
    }

    TEST_CASE("ABatchFollowsItsRingAndTheInteriorsEveryRegion") {
        constexpr region_coord distant{5, 0};
        for (const float clearance : {1.5F, 100.0F}) {
            CAPTURE(clearance);
            test::product_document document;
            auto world = channels::keyed_world({home, distant});
            test::cover::layer_of(world).door_clearance = clearance;
            tile_product_cache cache;
            struct answers {
                tile_region_products batches;
                std::shared_ptr<const world_interiors> interiors;
            };
            const auto publish_and_read = [&] {
                const auto publication = document.publish(world);
                world.same_catalog = true;
                const version_lease snapshot(publication.snapshot);
                return answers{
                    admitted_products(cache, snapshot, request_of(publication.context, home, 0, cover_channels)),
                    admitted_interiors(cache, snapshot, publication.context)};
            };
            const auto first = publish_and_read();
            // An overlay in the distant region moves no row of these products.
            test::set_tile(channels::resident(world, distant).planes.front().overlay, 5, channels::soil_key);
            const auto second = publish_and_read();
            const bool ring = clearance < 2.0F;
            CHECK((second.batches.cover == first.batches.cover) == ring);
            CHECK((second.batches.cover_flat == first.batches.cover_flat) == ring);
            CHECK(digests_of(second.batches) == digests_of(first.batches));
            CHECK((second.batches.cover->generation > first.batches.cover->generation) == !ring);
            CHECK(second.interiors->generation > first.interiors->generation);
            CHECK(channels::digest_of(*second.interiors) == channels::digest_of(*first.interiors));

            world.header.display_name = std::string("renamed");
            const auto renamed = publish_and_read();
            CHECK((handles_of(renamed.batches) == handles_of(second.batches)));
            CHECK((renamed.interiors == second.interiors));
        }
    }

    TEST_CASE("RowsOutliveTheDocument") {
        std::weak_ptr<const version> snapshot;
        tile_region_products read;
        std::shared_ptr<const world_description> described;
        std::shared_ptr<const world_interiors> interiors;
        channels::slot_values<std::uint64_t> rows{};
        std::uint64_t rooms = 0;
        {
            test::product_document document;
            const auto world = document.publish(keyed_world());
            snapshot = world.snapshot;
            const version_lease lease(world.snapshot);
            tile_product_cache cache;
            read = admitted_products(cache, lease, request_of(world.context, home, 1, every_channel));
            described = admitted_description(cache, lease, world.context.expected_lineage);
            interiors = admitted_interiors(cache, lease, world.context);
            rows = digests_of(read);
            rooms = channels::digest_of(*interiors);
        }
        CHECK(snapshot.expired());
        CHECK(digests_of(read) == rows);
        CHECK(described->resident.size() == 4);
        CHECK((described->resident.front() == home));
        CHECK(channels::digest_of(*interiors) == rooms);
        CHECK_FALSE((read.cover->instances.empty() || read.cover->text_utf16le.empty() || interiors->volumes.empty()));
    }

    TEST_CASE("BothReadsRefuseAlike") {
        for (const auto& world : requests::request_worlds()) {
            CAPTURE(world.name);
            test::legacy_product_document document;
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
            const old_answers old{kept.front(), admitted_description(warm, earlier, before.context.expected_lineage),
                                  admitted_interiors(warm, earlier, before.context)};

            const auto publication = document.publish(world.input);
            const auto snapshot = drafted(document.token(), publication, world.draft);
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
            for (std::size_t index = 0; index < world.interiors.size(); ++index) {
                CAPTURE(index);
                const auto& asked = world.interiors[index];
                auto request = channels::world_request_of(publication.context);
                request.expected_lineage += asked.other_lineage ? 1 : 0;
                request.expected_binding += asked.other_binding ? 1 : 0;
                tile_product_cache cold;
                check_interiors(cold, snapshot, request, asked, old);
                check_interiors(warm, snapshot, request, asked, old);
            }
            const auto still = read_before();
            for (std::size_t index = 0; index < kept.size(); ++index)
                CHECK((handles_of(still[index]) == handles_of(kept[index])));
            CHECK((admitted_interiors(warm, earlier, before.context) == old.interiors));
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
        const old_answers old{admitted_products(source, own, request), admitted_description(source, own, lineage),
                              admitted_interiors(source, own, world.context)};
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
            auto interiors = old.interiors;
            refusal = old.refusal;
            CHECK(read_world_interiors(cache, snapshot, {asked.expected_lineage, asked.expected_binding}, interiors,
                                       refusal) == expected);
            CHECK((refusal.reason == reason));
            CHECK_FALSE(refusal.has_key);
            CHECK((interiors == nullptr));
        };
        auto wrong = foreign_request;
        ++wrong.expected_lineage;

        enum class first_read : std::uint8_t { region, description, interiors };
        for (const auto first : {first_read::region, first_read::description, first_read::interiors}) {
            CAPTURE(static_cast<int>(first));
            tile_product_cache cache;
            check_both(cache, foreign, wrong, KHAOZ_ERROR_INVALID_ARGUMENT, refused::WrongLineage);
            check_both(cache, {}, request, KHAOZ_ERROR_STALE_HANDLE, refused::None);
            if (first == first_read::description)
                static_cast<void>(admitted_description(cache, own, lineage));
            if (first == first_read::interiors)
                static_cast<void>(admitted_interiors(cache, own, world.context));
            const auto read = admitted_products(cache, own, request);
            check_both(cache, foreign, foreign_request, KHAOZ_ERROR_WRONG_OWNER, refused::None);
            check_both(cache, foreign, wrong, KHAOZ_ERROR_INVALID_ARGUMENT, refused::WrongLineage);
            CHECK((handles_of(admitted_products(cache, own, request)) == handles_of(read)));
        }
        tile_product_cache described_only;
        static_cast<void>(admitted_description(described_only, foreign, foreign_lineage));
        check_both(described_only, own, request, KHAOZ_ERROR_WRONG_OWNER, refused::None);
        tile_product_cache interiors_only;
        static_cast<void>(admitted_interiors(interiors_only, foreign, other.context));
        check_both(interiors_only, own, request, KHAOZ_ERROR_WRONG_OWNER, refused::None);
    }

    TEST_CASE("RetireDropsOnlyWhatItNames") {
        constexpr std::uint32_t unknown_bits = ~every_channel;
        test::product_document document;
        const auto world = document.publish(keyed_world());
        const version_lease snapshot(world.snapshot);
        tile_product_cache cache;
        const std::weak_ptr described(admitted_description(cache, snapshot, world.context.expected_lineage));
        const std::weak_ptr interiors(admitted_interiors(cache, snapshot, world.context));
        const std::array<std::pair<region_coord, std::int32_t>, 4> places{
            {{home, 0}, {home, 1}, {east, 0}, {wrapped, 0}}};
        for (std::size_t dropped = 0; dropped < channels::region_channels.size(); ++dropped) {
            const auto channel = channels::region_channels.at(dropped);
            CAPTURE(channel);
            std::vector<std::pair<std::size_t, std::weak_ptr<const void>>> kept, gone;
            for (const auto& [region, plane] : places) {
                const auto handles = handles_of(
                    admitted_products(cache, snapshot, request_of(world.context, region, plane, every_channel)));
                const bool named = (region == home && (plane == 0 || (channel & cover_channels) != 0)) ||
                                   (channel & catalog_channels) != 0;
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
        CHECK_FALSE(interiors.expired());

        // A batch goes with its region, whichever plane the call names.
        const std::weak_ptr batch(
            admitted_products(cache, snapshot, request_of(world.context, east, 0, tile_channel::Cover)).cover);
        const std::weak_ptr flat(
            admitted_products(cache, snapshot, request_of(world.context, east, 1, tile_channel::CoverFlat)).cover_flat);
        cache.retire(east, 7, tile_channel::Cover);
        CHECK(batch.expired());
        CHECK_FALSE(flat.expired());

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
