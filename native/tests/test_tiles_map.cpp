#include "worlddata/tiles/collision_map.hpp"

#include "abi/worldstore_document.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/product_read.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <deque>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::flag_list;
using test::flat;
using test::map_input;
using test::map_row;
using test::two_plane_map;

struct map_result {
    khaoz_status status;
    khaoz_tiles_publication_info info{};
    refusal_detail refusal;
};

map_result apply_map(document& owner, std::uint64_t lineage, const map_input& input,
                     const khaoz_tiles_publication_info& base) {
    std::vector<map_region_change> regions;
    regions.reserve(input.rows.size());
    for (const auto& [region, flags] : input.rows)
        regions.push_back({region, flags ? std::optional<std::span<const std::uint16_t>>(*flags) : std::nullopt});
    map_result result;
    result.status = apply_map_patch(owner, lineage, {base.lineage, base.generation, input.planes, regions, input.order},
                                    result.info, result.refusal);
    return result;
}

/// One registered document that only the map kernel writes.
class map_document {
  public:
    map_document() { REQUIRE(acquire_document(owner_.token, writer_) == KHAOZ_OK); }

    [[nodiscard]] registered_document& writer() const noexcept { return *writer_; }
    [[nodiscard]] const khaoz_tiles_publication_info& last() const noexcept { return last_; }

    [[nodiscard]] map_result apply(const map_input& input) {
        return apply_map(writer_->data, writer_->lineage, input, last_);
    }

    [[nodiscard]] test::product_publication publish(const map_input& input) {
        const auto result = apply(input);
        REQUIRE(result.status == KHAOZ_OK);
        REQUIRE_FALSE(result.refusal.admission_reason);
        last_ = result.info;
        return {owner_.token, last_};
    }

  private:
    test::OwnedWorldDocument owner_;
    std::shared_ptr<registered_document> writer_;
    khaoz_tiles_publication_info last_{};
};

} // namespace

namespace khaoz::worlddata::tiles::trace {
namespace {

std::int32_t integer(row_reader& input) { return std::bit_cast<std::int32_t>(input.word()); }

std::vector<region_coord> read_regions(row_reader& input) {
    std::vector<region_coord> regions;
    for (auto count = input.word(); count != 0; --count) {
        const auto rx = integer(input);
        regions.push_back({rx, integer(input)});
    }
    return regions;
}

map_input read_patch(row_reader& input, std::int32_t planes) {
    map_input patch{{}, {}, planes};
    for (const auto region : read_regions(input))
        patch.rows.push_back({region, std::nullopt});
    for (auto count = input.word(); count != 0; --count) {
        const auto rx = integer(input), rz = integer(input);
        flag_list flags(static_cast<std::size_t>(planes) * plane_tiles);
        for (auto writes = input.word(); writes != 0; --writes) {
            const auto index = input.word();
            flags.at(index) = static_cast<std::uint16_t>(input.word());
        }
        patch.rows.push_back({{rx, rz}, std::move(flags)});
    }
    patch.order = read_regions(input);
    return patch;
}

} // namespace

void replay_map(const tile_command& step, row_sink& sink) {
    constexpr std::array<std::string_view, 2> operations{"flags-at", "key-order"};
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE(operation - 1 < operations.size());
    REQUIRE(inventory_member(step.entry, "operation").string() == operations.at(operation - 1));

    const auto planes = integer(input);
    std::vector<tile_coord> reads;
    for (auto count = input.word(); count != 0; --count) {
        const auto x = integer(input), z = integer(input);
        reads.push_back({x, z, integer(input)});
    }
    // Every version is read after the last publication, so an earlier read has to survive the later ones.
    map_document map;
    test::exported_map exported;
    std::vector<std::shared_ptr<const version>> published;
    std::deque<test::product_publication> leased;
    while (!input.remaining().empty()) {
        const auto patch = read_patch(input, planes);
        const auto next = map.publish(patch);
        REQUIRE_FALSE(admit_map(*next.snapshot, next.context).reason);
        published.push_back(next.snapshot);
        exported.publish(patch);
        leased.emplace_back(exported.token(), exported.last());
    }

    const auto add_order = [&](manifest_frame& rows, const auto& order) {
        if (operation != 2)
            return;
        rows.number(3, field_type::u32, std::optional(static_cast<std::uint32_t>(order.size())));
        for (const auto region : order) {
            rows.signed_word(4, region.rx);
            rows.signed_word(5, region.rz);
        }
    };
    manifest_frame stored, copied;
    for (const auto& snapshot : published) {
        const auto view = map_view(*snapshot);
        for (const auto tile : reads) {
            stored.present_row(1, view.flags(region_of(tile.x, tile.z)) != nullptr);
            stored.number(2, field_type::u16, std::optional(flags_at(view, tile)));
        }
        add_order(stored, view.order);
    }
    for (const auto& publication : leased) {
        const auto copy = test::copy_map(publication.lease.token, publication.context);
        for (const auto tile : reads) {
            copied.present_row(1, copy.stores(region_of(tile.x, tile.z)));
            copied.number(2, field_type::u16, std::optional(copy.at(tile)));
        }
        add_order(copied, copy.keys);
    }
    compare_frame(step.expected, copied.encode(step.input.step));
    sink.append(step, stored.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

constexpr region_coord east{3, 0}, north_west{-1, 2}, origin{0, 0}, added{-7, -7};

void check_map(const version& snapshot, const map_input& expected) {
    const auto view = map_view(snapshot);
    CHECK(view.plane_count == expected.planes);
    CHECK(std::ranges::equal(view.order, expected.order));
    REQUIRE(expected.rows.size() == expected.order.size());
    for (const auto& row : expected.rows) {
        const auto region = row.region;
        CAPTURE(region.rx);
        CAPTURE(region.rz);
        flag_list read;
        for (std::int32_t plane = 0; plane < expected.planes; ++plane)
            for (std::int32_t z = 0; z < 64; ++z)
                for (std::int32_t x = 0; x < 64; ++x)
                    read.push_back(flags_at(view, {region.rx * 64 + x, region.rz * 64 + z, plane}));
        CHECK((read == row.flags));
    }
}

struct malformed_map {
    std::string_view fault;
    map_input input;
};

TEST_CASE("AMalformedMapPatchKeepsThePublishedGenerationOrderAndFlags" * doctest::test_suite("tiles_map")) {
    const auto base = two_plane_map();
    const auto walled = flat(2, {{0, 4}});
    const auto patch = [&](std::vector<map_row> rows, std::vector<region_coord> order) {
        // Each fault follows a valid row that has to stay unpublished.
        rows.insert(rows.begin(), {east, walled});
        return map_input{std::move(rows), std::move(order), 2};
    };
    const std::vector<region_coord> grown{east, north_west, origin, added};
    const std::vector<malformed_map> faults{
        {"last region one flag short", patch({{added, walled}, {origin, flag_list(8191)}}, grown)},
        {"last region one flag over", patch({{added, walled}, {origin, flag_list(8193)}}, grown)},
        {"region given twice", patch({{added, walled}, {added, walled}}, grown)},
        {"region left out of the order", patch({{added, walled}}, base.order)},
        {"order names a region without flags", patch({}, grown)},
        {"order repeats a region", patch({}, {east, north_west, north_west})},
        {"order keeps a removed region", patch({{origin, std::nullopt}}, base.order)},
        {"another plane count",
         {{{east, flat(1)}, {north_west, flat(1)}, {origin, flat(1)}}, {east, north_west, origin}, 1}},
    };

    map_document map;
    const auto earlier = map.publish(base);
    for (const auto& malformed : faults) {
        CAPTURE(malformed.fault);
        const auto result = map.apply(malformed.input);
        CHECK(result.status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK_FALSE(result.refusal.admission_reason);
        CHECK(result.info.generation == 0);
        const auto fresh = map.writer().data.lease_current();
        CHECK(fresh->generation() == earlier.snapshot->generation());
        check_map(*fresh, base);
        check_map(*earlier.snapshot, base);
    }

    auto corrected = faults.front().input;
    corrected.rows.back().flags = walled;
    const auto current = map.publish(corrected);
    CHECK(current.snapshot->generation() == earlier.snapshot->generation() + 1);
    corrected.rows.push_back(base.rows.at(1));
    check_map(*current.snapshot, corrected);
    check_map(*earlier.snapshot, base);
}

TEST_CASE("AFirstMapPatchNeedsAPlaneAndNoEarlierPublication" * doctest::test_suite("tiles_map")) {
    map_document map;
    for (const std::int32_t planes : {0, -1}) {
        CAPTURE(planes);
        CHECK(map.apply({{}, {}, planes}).status == KHAOZ_ERROR_INVALID_ARGUMENT);
    }
    auto& writer = map.writer();
    for (const auto& base :
         {khaoz_tiles_publication_info{writer.lineage, 0, 0, 0, 0}, khaoz_tiles_publication_info{0, 1, 0, 0, 0}}) {
        const auto result = apply_map(writer.data, writer.lineage, {{}, {}, 1}, base);
        CHECK(result.status == KHAOZ_OK);
        CHECK(result.refusal.admission_reason == KHAOZ_TILES_WRONG_LINEAGE);
    }
    CHECK(apply_map(writer.data, 0, {{}, {}, 1}, {}).refusal.admission_reason == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK(writer.data.lease_current()->generation() == 0);
    CHECK(map.publish({{}, {}, 1}).snapshot->generation() == 1);

    document unadmitted;
    static_cast<void>(unadmitted.publish());
    CHECK(apply_map(unadmitted, writer.lineage, {{}, {}, 1}, {}).refusal.admission_reason == KHAOZ_TILES_WRONG_FAMILY);
}

TEST_CASE("MapAdmissionChecksFamilyThenOwnerThenBinding" * doctest::test_suite("tiles_map")) {
    map_document map, other;
    test::product_document world;
    const auto own = map.publish(two_plane_map());
    const auto foreign = other.publish(two_plane_map());
    const auto tiles_read = world.publish(test::empty_world());
    REQUIRE(foreign.snapshot->generation() == own.snapshot->generation());
    REQUIRE(tiles_read.snapshot->generation() == own.snapshot->generation());
    REQUIRE(tiles_read.context.expected_binding == 0);

    const auto reason = [](const test::product_publication& read, const khaoz_tiles_read_context& context) {
        const auto result = admit_map(*read.snapshot, context);
        CHECK(result.value.admitted == (result.reason ? 0 : 1));
        return result.reason;
    };
    CHECK(reason(tiles_read, tiles_read.context) == KHAOZ_TILES_WRONG_FAMILY);
    CHECK(reason(tiles_read, own.context) == KHAOZ_TILES_WRONG_FAMILY);
    auto bound = own.context;
    bound.expected_binding = 1;
    CHECK(reason(own, bound) == KHAOZ_TILES_WRONG_BINDING);
    CHECK(reason(foreign, bound) == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK(reason(own, foreign.context) == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK_FALSE(reason(own, own.context));
    CHECK(admit_map(*own.snapshot, own.context).value.generation == own.snapshot->generation());

    khaoz_tiles_requirement residents{};
    residents.context = own.context;
    residents.operation = static_cast<std::uint8_t>(KHAOZ_TILES_RESIDENTS);
    CHECK(admit(*own.snapshot, residents).reason == KHAOZ_TILES_WRONG_FAMILY);
    CHECK(admit_product(*own.snapshot, own.context, product_need::world).reason == KHAOZ_TILES_WRONG_FAMILY);
}

TEST_CASE("AMapPatchNeedsItsOwnFamilyOwnerAndCurrentGeneration" * doctest::test_suite("tiles_map")) {
    const auto input = two_plane_map();
    map_document map, other;
    test::product_document world;
    const auto first = map.publish(input);
    const auto foreign = other.publish(input);
    const auto tiles_read = world.publish(test::empty_world());
    std::shared_ptr<registered_document> tiles_writer;
    REQUIRE(acquire_document(world.token(), tiles_writer) == KHAOZ_OK);

    const auto reason = [&](registered_document& target, std::uint64_t lineage,
                            const khaoz_tiles_publication_info& base) {
        const auto before = target.data.lease_current()->generation();
        const auto result = apply_map(target.data, lineage, input, base);
        CHECK(result.status == KHAOZ_OK);
        CHECK(result.info.lineage == 0);
        CHECK(target.data.lease_current()->generation() == before);
        return result.refusal.admission_reason;
    };
    const khaoz_tiles_publication_info tiles_base{tiles_writer->lineage, tiles_read.snapshot->generation(), 0, 0, 0};
    CHECK(reason(*tiles_writer, tiles_writer->lineage, tiles_base) == KHAOZ_TILES_WRONG_FAMILY);
    auto& writer = map.writer();
    REQUIRE(other.last().generation == map.last().generation);
    // Each line changes the patch, the writer's identity, then both, which leaves the published map to refuse.
    CHECK(reason(writer, writer.lineage, other.last()) == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK(reason(writer, other.writer().lineage, map.last()) == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK(reason(writer, other.writer().lineage, other.last()) == KHAOZ_TILES_WRONG_LINEAGE);

    const auto stale = map.last();
    auto edited = input;
    edited.rows.front().flags = flat(2);
    const auto current = map.publish(edited);
    CHECK(reason(writer, writer.lineage, stale) == KHAOZ_TILES_STALE_BASE);
    CHECK(reason(writer, writer.lineage, {}) == KHAOZ_TILES_STALE_BASE);
    check_map(*current.snapshot, edited);
    check_map(*first.snapshot, input);
    check_map(*foreign.snapshot, input);
}

TEST_CASE("AMapPatchPublishesOnlyWhatChanged" * doctest::test_suite("tiles_map")) {
    map_document map;
    auto input = two_plane_map();
    const auto first = map.publish(input);
    auto repeated = input;
    repeated.rows.push_back({added, std::nullopt});
    CHECK(map.publish(repeated).snapshot->generation() == first.snapshot->generation());

    input.order = {origin, east, north_west};
    const auto reordered = map.publish(input);
    const auto moved = diff(*first.snapshot, *reordered.snapshot);
    REQUIRE(moved.size() == 1);
    CHECK((moved.front().key == tile_key(map_kind)));

    const auto removed = map.publish({{{east, std::nullopt}}, {origin, north_west}, 2});
    const auto changes = diff(*reordered.snapshot, *removed.snapshot);
    REQUIRE(changes.size() == 2);
    CHECK((changes.front().key == tile_key(flags_kind, east)));
    CHECK(changes.front().kind == change_kind::removed);
    CHECK((changes.back().key == tile_key(map_kind)));
    CHECK(flags_at(map_view(*removed.snapshot), {3 * 64 + 1, 1, 0}) == blocked_flags);
    CHECK(flags_at(map_view(*reordered.snapshot), {3 * 64 + 1, 1, 0}) == 0);
}

TEST_CASE("AMapCopyIsSizedOnlyWhenBothCountsFitThirtyTwoBits" * doctest::test_suite("tiles_map")) {
    struct sized {
        std::uint64_t regions;
        std::int32_t planes;
        std::optional<map_copy_sizes> expected;
    };
    // The last two wrap to zero flags in 64 bits when nothing stops them first.
    const std::array cases{sized{0, 2147483647, map_copy_sizes{0, 0}},
                           sized{3, 2, map_copy_sizes{3, 24576}},
                           sized{1048575, 1, map_copy_sizes{1048575, 4294963200}},
                           sized{1048576, 1, std::nullopt},
                           sized{1, 1048575, map_copy_sizes{1, 4294963200}},
                           sized{1, 1048576, std::nullopt},
                           sized{262143, 4, map_copy_sizes{262143, 4294950912}},
                           sized{262144, 4, std::nullopt},
                           sized{67108864, 67108864, std::nullopt},
                           sized{17179869184, 1073741824, std::nullopt}};
    for (const auto& map : cases) {
        CAPTURE(map.regions);
        CAPTURE(map.planes);
        CHECK((copy_sizes(map.regions, map.planes) == map.expected));
    }
}

TEST_CASE("AFailureWhileDraftingAMapLeavesNothingToPublish" * doctest::test_suite("tiles_map")) {
    map_document map;
    const auto base = two_plane_map();
    const auto earlier = map.publish(base);
    auto& data = map.writer().data;
    // A pending block of another type makes the last region's draft throw after the first one is staged.
    data.draft<admission_block>(tile_key(flags_kind, added), change_cause::edit);
    const map_input patch{{{east, flat(2)}, {added, flat(2)}}, {east, north_west, origin, added}, 2};
    CHECK_THROWS_AS(static_cast<void>(map.apply(patch)), std::invalid_argument);
    const auto after = data.publish();
    CHECK(diff(*earlier.snapshot, *after).empty());
    check_map(*after, base);
}

} // namespace
