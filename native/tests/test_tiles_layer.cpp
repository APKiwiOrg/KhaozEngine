#include "worlddata/tiles/layer.hpp"

#include "counted_allocations.hpp"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_product_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <latch>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>
#include <type_traits>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

using heights_layer = layer<std::int16_t>;

// Nothing that a region holds can be written, and nothing becomes a layer without a word.
static_assert(!std::is_assignable_v<decltype(std::declval<heights_layer&>()[0]), std::int16_t>);
static_assert(!std::is_assignable_v<decltype(*std::declval<heights_layer&>().begin()), std::int16_t>);
static_assert(std::is_same_v<decltype(std::declval<heights_layer&>().data()), const std::int16_t*>);
static_assert(!std::is_convertible_v<std::span<const std::int16_t>, heights_layer>);
static_assert(!std::is_convertible_v<const native_block&, heights_layer>);
static_assert(!std::is_copy_constructible_v<native_block> && !std::is_move_constructible_v<native_block>);
static_assert(!std::is_constructible_v<native_block, const heights_layer&>);
static_assert(!std::is_constructible_v<native_block, const block_share&>);
static_assert(std::is_convertible_v<const heights_layer&, std::span<const std::int16_t>>);
static_assert(!layer_element<std::int32_t> && !layer_element<std::int8_t> && !layer_element<bool>);

constexpr std::size_t region_tiles = 4096;
constexpr region_coord home{0, 0}, east{1, 0};

/// Three layers of a whole region on one plane.
test::region_draft ground(region_coord region) {
    auto body = test::empty_region(region);
    auto& plane = body.planes.front();
    plane.heights.emplace(region_tiles, std::int16_t{25});
    plane.underlay.emplace(region_tiles, std::uint16_t{9});
    plane.settings.emplace(region_tiles);
    return body;
}
constexpr std::size_t ground_layers = 3, ground_bytes = region_tiles * 5;

const region_plane& ground_of(const version& snapshot, region_coord region) {
    const auto* body = find_region(snapshot, region);
    REQUIRE(body != nullptr);
    return body->planes.front();
}

template <class T> T& writable(std::optional<T>& value) {
    if (!value)
        throw std::logic_error("A fixture misses a value");
    return *value;
}

template <class T> std::vector<T> counting(std::size_t length) {
    std::vector<T> values(length);
    for (std::size_t i = 0; i < length; ++i)
        values[i] = static_cast<T>(7 * i + 1);
    return values;
}

/// One patch with every region of a document, which a test can break before it sends it.
class region_patch {
  public:
    region_patch() {
        desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
        desc.header = bytes(header_);
        desc.header_bytes = static_cast<std::uint32_t>(header_.size());
        desc.all_residents = desc.has_order_cause = 1;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
    }

    void put(region_coord region, std::string rows) {
        rows_.push_back(std::make_unique<std::string>(std::move(rows)));
        khaoz_tiles_patch_region row{};
        row.rx = region.rx;
        row.rz = region.rz;
        row.action = KHAOZ_TILES_UPSERT;
        row.rows = bytes(*rows_.back());
        row.row_bytes = static_cast<std::uint32_t>(rows_.back()->size());
        row.ordinal = static_cast<std::uint32_t>(regions_.size());
        regions_.push_back(row);
        desc.regions = regions_.data();
        desc.region_count = static_cast<std::uint32_t>(regions_.size());
    }

    void put(const test::region_draft& body) { put(body.coord, encode_region_rows(test::store_region(body))); }

    void clear() {
        regions_.clear();
        rows_.clear();
        desc.region_count = 0;
    }

    /// Answers on the current version of the document, which it keeps in mind when it published one.
    khaoz_status send() {
        khaoz_tiles_publication_info info{};
        refusal = {};
        const auto status = khaoz_tiles_apply_patch(owner.token, &desc, &info, &refusal);
        if (status == KHAOZ_OK && refusal.present == 0) {
            desc.lineage = info.lineage;
            desc.expected_base = info.generation;
            desc.prior_binding = info.binding;
        }
        return status;
    }

    [[nodiscard]] std::shared_ptr<document> writer() const {
        std::shared_ptr<document> found;
        REQUIRE(acquire_document(owner.token, found) == KHAOZ_OK);
        return found;
    }

    [[nodiscard]] std::uint64_t generation() const { return writer()->lease_current()->generation(); }

    test::OwnedWorldDocument owner;
    khaoz_tiles_patch_desc desc{};
    khaoz_tiles_refusal refusal{};

  private:
    static const std::uint8_t* bytes(const std::string& text) {
        const void* data = text.data();
        return static_cast<const std::uint8_t*>(data);
    }

    std::string header_ = encode_manifest_rows(test::empty_world().header);
    std::vector<std::unique_ptr<std::string>> rows_;
    std::vector<khaoz_tiles_patch_region> regions_;
};

using body_change = std::function<void(test::region_draft&)>;

struct body_pair {
    std::string name;
    test::region_draft lhs, rhs;
    bool same = false;
};

/// Every field of the rows holds something: two planes with six layers, and null slots among the objects and markers.
test::region_draft rich_body() {
    auto body = test::empty_region({2, 3}, 2);
    std::size_t length = 3;
    for (auto& plane : body.planes) {
        plane.heights.emplace(counting<std::int16_t>(length));
        plane.underlay.emplace(counting<std::uint16_t>(length));
        plane.overlay.emplace(counting<std::uint16_t>(length));
        plane.overlay_shape.emplace(counting<std::uint8_t>(length));
        plane.overlay_rotation.emplace(counting<std::uint8_t>(length));
        plane.settings.emplace(counting<std::uint8_t>(length));
        ++length;
    }
    for (const std::int32_t x : {130, 131}) {
        auto object = test::stored_object("oak", {x, 200, 1}, -9);
        object.tags = manifest_text_rows{std::string("tree"), std::nullopt};
        body.objects.emplace_back(object);
        auto& marker = body.markers.emplace_back().emplace();
        marker.name = std::string("gate");
        marker.x = x;
        marker.z = 201;
        marker.plane = 1;
        marker.tags = manifest_text_rows{std::string("door"), std::nullopt};
    }
    body.objects.emplace_back();
    body.markers.emplace_back();
    return body;
}

/// Pairs that differ in one thing, or in one thing that their rows leave out.
class pair_list {
  public:
    void differ(std::string name, const body_change& change, const body_change& before = [](test::region_draft&) {}) {
        add(std::move(name), change, false, before);
    }
    void agree(std::string name, const body_change& change, const body_change& before = [](test::region_draft&) {}) {
        add(std::move(name), change, true, before);
    }

    std::vector<body_pair> pairs;

  private:
    void add(std::string name, const body_change& change, bool same, const body_change& before) {
        auto& pair = pairs.emplace_back(body_pair{std::move(name), rich_body(), {}, same});
        before(pair.lhs);
        pair.rhs = pair.lhs;
        change(pair.rhs);
    }
};

void add_layer_pairs(pair_list& list) {
    const auto of_layer = [&](std::string_view name, unsigned bit, auto values) {
        for (const std::size_t plane : {0U, 1U}) {
            const auto of = std::string(name) + " of plane " + std::to_string(plane) + ", ";
            const auto change = [=](auto edit) {
                return [=](test::region_draft& body) { edit(body.planes.at(plane).*values); };
            };
            const auto uncover = [=](test::region_draft& body) {
                body.planes.at(plane).coverage = static_cast<std::uint8_t>(region_plane::full & ~bit);
            };
            const auto other_value =
                change([](auto& layer) { test::set_tile(layer, required_row(layer).size() - 1, 99); });
            list.differ(of + "a value", other_value);
            const auto none = change([](auto& layer) { layer.reset(); });
            const auto empty = change([](auto& layer) { layer.emplace(); });
            list.differ(of + "no layer", none);
            list.differ(of + "an empty one", empty);
            list.differ(of + "an empty one and none", empty, none);
            list.differ(of + "a shorter one", change([](auto& layer) {
                            test::change_layer(layer, [](auto& numbers) { numbers.pop_back(); });
                        }));
            list.differ(of + "not covered", uncover);
            list.agree(of + "another buffer",
                       change([](auto& layer) { test::change_layer(layer, [](const auto&) {}); }));
            list.agree(of + "a value that is not covered", other_value, uncover);
        }
    };
    of_layer("heights", 1, &region_plane::heights);
    of_layer("underlay", 2, &region_plane::underlay);
    of_layer("overlay", 4, &region_plane::overlay);
    of_layer("shape", 8, &region_plane::overlay_shape);
    of_layer("rotation", 16, &region_plane::overlay_rotation);
    of_layer("settings", 32, &region_plane::settings);
}

/// The pairs of the objects or the markers, whose text is the key or the name.
void add_item_pairs(pair_list& list, const std::string& kind, auto items, auto text, auto covered) {
    const auto of = [&](std::string_view what) { return kind + ", " + std::string(what); };
    const auto first = [=](const auto& edit) {
        return [=](test::region_draft& body) { edit(writable((body.*items).front())); };
    };
    const auto uncover = [=](test::region_draft& body) { body.*covered = false; };
    const std::u16string_view same_text = kind == "objects" ? u"oak" : u"gate";
    const auto one_less = [=](test::region_draft& body) { (body.*items).pop_back(); };
    list.differ(of("x"), first([](auto& item) { ++item.x; }));
    list.differ(of("z"), first([](auto& item) { ++item.z; }));
    list.differ(of("plane"), first([](auto& item) { ++item.plane; }));
    list.differ(of("text"), first([=](auto& item) { item.*text = std::string("elm"); }));
    const auto no_text = first([=](auto& item) { (item.*text).reset(); });
    list.differ(of("no text"), no_text);
    list.differ(of("an empty text and none"), first([=](auto& item) { item.*text = std::string{}; }), no_text);
    list.differ(of("the other form of a text"), first([=](auto& item) { item.*text = std::u16string(same_text); }));
    const auto no_tags = first([](auto& item) { item.tags.reset(); });
    list.differ(of("no tags"), no_tags);
    list.differ(of("empty tags and none"), first([](auto& item) { item.tags.emplace(); }), no_tags);
    list.differ(of("one tag less"), first([](auto& item) { writable(item.tags).pop_back(); }));
    list.differ(of("a tag"), first([](auto& item) { writable(item.tags).front() = std::string("bush"); }));
    list.differ(of("a null tag"), first([](auto& item) { writable(item.tags).front().reset(); }));
    list.differ(of("the order of the tags"), first([](auto& item) { std::ranges::reverse(writable(item.tags)); }));
    list.differ(of("a null slot"), [=](test::region_draft& body) { (body.*items).front().reset(); });
    list.differ(of("one slot less"), one_less);
    list.differ(of("the order"), [=](test::region_draft& body) { std::swap((body.*items)[0], (body.*items)[1]); });
    list.differ(of("not covered"), uncover);
    list.agree(of("a slot that is not covered"), one_less, uncover);
}

std::vector<body_pair> body_pairs() {
    pair_list list;
    list.agree("nothing", [](test::region_draft&) {});
    list.differ("region x", [](test::region_draft& body) { ++body.coord.rx; });
    list.differ("region z", [](test::region_draft& body) { ++body.coord.rz; });
    list.differ("one plane less", [](test::region_draft& body) { body.planes.pop_back(); });
    list.differ("the order of the planes", [](test::region_draft& body) { std::ranges::reverse(body.planes); });
    add_layer_pairs(list);
    add_item_pairs(list, "objects", &test::region_draft::objects, &region_object::archetype_id,
                   &test::region_draft::objects_covered);
    add_item_pairs(list, "markers", &test::region_draft::markers, &manifest_marker::name,
                   &test::region_draft::markers_covered);
    list.differ("object id", [](test::region_draft& body) { ++writable(body.objects.front()).id; });
    // A turn is compared as it is stored, not as the quarter that it means.
    list.differ("object rotation", [](test::region_draft& body) { writable(body.objects.front()).rotation += 4; });
    return std::move(list.pairs);
}

template <class T> void check_lengths() {
    for (const std::size_t length : {0U, 1U, 5U, 100U, 4096U, 4097U}) {
        CAPTURE(length);
        const auto memory = test::live_allocations();
        static_cast<void>(layer<T>(length));
        CHECK(test::live_allocations() == memory);
        auto source = counting<T>(length);
        const auto wanted = source;
        const auto before = measure_blocks();
        const layer<T> values(source);
        std::ranges::fill(source, T{});
        CHECK(values.size() == length);
        CHECK(values.empty() == (length == 0));
        CHECK(std::ranges::equal(values, wanted));
        CHECK(std::ranges::equal(std::span<const T>(values), wanted));
        REQUIRE(values.data() != nullptr);
        CHECK(std::bit_cast<std::uintptr_t>(values.data()) % 16 == 0);
        CHECK_THROWS_AS(static_cast<void>(values.at(length)), std::out_of_range);
        CHECK(std::ranges::count(layer<T>(length), T{}) == static_cast<std::ptrdiff_t>(length));
        CHECK((measure_blocks() ==
               block_usage{before.blocks + 1, before.bytes + length * sizeof(T), before.holders + 1}));

        const layer<T> again(wanted), longer(counting<T>(length + 1));
        CHECK(again.data() != values.data());
        CHECK((again == values));
        CHECK_FALSE((longer == values));
        if (length == 0)
            continue;
        CHECK(values.at(length - 1) == wanted.back());
        auto other = wanted;
        ++other.back();
        CHECK_FALSE((layer<T>(other) == values));
    }
    CHECK_FALSE((std::optional<layer<T>>() == std::optional<layer<T>>(std::in_place)));
}

/// Whether two bodies had the same rows when each of them was encoded.
bool same_encoding(const test::region_draft& lhs, const test::region_draft& rhs) {
    return encode_region_rows(test::store_region(lhs)) == encode_region_rows(test::store_region(rhs));
}

struct broken_body {
    std::string_view name;
    body_change change;
};

/// Every body that has no rows and fits in the memory of a test.
std::vector<broken_body> broken_bodies() {
    const auto bad = [] { return std::string("\xff"); };
    return {{"no planes", [](test::region_draft& body) { body.planes.clear(); }},
            {"a seventh layer", [](test::region_draft& body) { body.planes.back().coverage = 0x40; }},
            {"the key of an object",
             [=](test::region_draft& body) { writable(body.objects.front()).archetype_id = bad(); }},
            {"the tag of an object",
             [=](test::region_draft& body) { writable(body.objects.front()).tags = manifest_text_rows{bad()}; }},
            {"the name of a marker", [=](test::region_draft& body) { writable(body.markers.front()).name = bad(); }},
            {"the tag of a marker",
             [=](test::region_draft& body) { writable(body.markers.front()).tags = manifest_text_rows{bad()}; }}};
}

} // namespace

TEST_SUITE("tiles_layer") {
    TEST_CASE("ALayerKeepsItsValuesAtAnyLength") {
        check_lengths<std::int16_t>();
        check_lengths<std::uint16_t>();
        check_lengths<std::uint8_t>();
    }

    TEST_CASE("ALayerSharesTheBlockItIsMadeFrom") {
        const auto start = measure_blocks();
        auto block = std::make_unique<native_block>(KHAOZ_TILES_BLOCK_SHORTS, 5U);
        CHECK((block->kind() == KHAOZ_TILES_BLOCK_SHORTS && block->count() == 5));
        CHECK(std::ranges::count(layer_values<std::uint16_t>(*block), 0) == 5);
        layer_values<std::uint16_t>(*block)[4] = 65535;
        std::optional<layer<std::uint16_t>> keys(std::in_place, *block);
        const heights_layer heights(*block);
        CHECK(required_row(keys).data() == layer_values<std::uint16_t>(*block).data());
        CHECK((required_row(keys).at(4) == 65535 && heights.at(4) == -1));
        CHECK_THROWS_AS(static_cast<void>(layer<std::uint8_t>(*block)), std::invalid_argument);
        CHECK_THROWS_AS(static_cast<void>(layer_values<std::uint8_t>(*block)), std::invalid_argument);

        // Every one of them is a holder, the object that can write too.
        CHECK((measure_blocks() == block_usage{start.blocks + 1, start.bytes + 10, start.holders + 3}));
        block.reset();
        keys = layer<std::uint16_t>(3);
        CHECK(heights.at(4) == -1);
        CHECK((measure_blocks() == block_usage{start.blocks + 2, start.bytes + 16, start.holders + 2}));
    }

    TEST_CASE("ABlockOfValuesRefusesAKindOfRowsAndASizePast32Bits") {
        const auto start = measure_blocks();
        for (const auto kind : {KHAOZ_TILES_BLOCK_OBJECTS, KHAOZ_TILES_BLOCK_MARKERS})
            CHECK_THROWS_AS(static_cast<void>(native_block(kind, 1U)), std::invalid_argument);
        constexpr auto most = std::numeric_limits<std::uint32_t>::max();
        CHECK_THROWS_AS(static_cast<void>(native_block(KHAOZ_TILES_BLOCK_SHORTS, most)), std::length_error);
        CHECK_THROWS_AS(static_cast<void>(block_count(std::size_t{most} + 1)), std::length_error);
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("VersionsShareWhatAPatchLeavesAlone") {
        auto input = test::empty_world();
        input.residents = {ground(home), ground(east)};
        auto edited = input;
        test::set_tile(edited.residents.back().planes.front().heights, 7, 99);
        const auto start = measure_blocks();
        {
            test::product_document document;
            auto first = document.publish(input).snapshot;
            const auto held = measure_blocks();
            CHECK((held == block_usage{start.blocks + 2 * ground_layers, start.bytes + 2 * ground_bytes,
                                       start.holders + 2 * ground_layers}));
            const auto second = document.publish(edited).snapshot;
            const auto &before = ground_of(*first, home), &after = ground_of(*second, home);
            CHECK(required_row(before.heights).data() == required_row(after.heights).data());
            CHECK(required_row(before.underlay).data() == required_row(after.underlay).data());
            CHECK(required_row(before.settings).data() == required_row(after.settings).data());
            CHECK(required_row(ground_of(*first, east).heights).at(7) == 25);
            CHECK(required_row(ground_of(*second, east).heights).at(7) == 99);
            // A patch of bytes brings every layer of a changed region again, in new blocks.
            CHECK(measure_blocks().bytes == held.bytes + ground_bytes);

            // The layers that only the first version had go with it.
            first.reset();
            CHECK((measure_blocks() == held));
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("ADraftSharesTheLayersThatItDoesNotReplace") {
        constexpr auto key = tile_key(region_kind, home);
        const auto start = measure_blocks();
        {
            document owner;
            owner.draft<region_block>(key, change_cause::edit) = test::store_region(ground(home));
            const auto first = owner.publish();
            const auto held = measure_blocks();
            test::set_tile(owner.draft<region_block>(key, change_cause::edit).planes.front().settings, 3, 1);
            const auto second = owner.publish();
            const auto &before = ground_of(*first, home), &after = ground_of(*second, home);
            CHECK(required_row(before.heights).data() == required_row(after.heights).data());
            CHECK(required_row(before.underlay).data() == required_row(after.underlay).data());
            CHECK((required_row(before.settings).at(3) == 0 && required_row(after.settings).at(3) == 1));
            CHECK((measure_blocks() ==
                   block_usage{held.blocks + 1, held.bytes + region_tiles, held.holders + ground_layers}));
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("TheLastHolderLetsABufferGoOnItsOwnThread") {
        const auto start = measure_blocks();
        std::latch let_go{1};
        std::int64_t read = 0;
        std::jthread reader;
        {
            region_patch patch;
            patch.put(ground(home));
            REQUIRE(patch.send() == KHAOZ_OK);
            test::RetainedLease lease;
            khaoz_worldstore_lease_info head{};
            REQUIRE(khaoz_worldstore_lease_current(patch.owner.token, &head) == KHAOZ_OK);
            lease.token = head.lease;
            std::shared_ptr<const version> snapshot;
            REQUIRE(acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
            reader = std::jthread([&, held = std::move(snapshot)]() mutable {
                let_go.wait();
                for (const auto height : required_row(find_region(*held, home)->planes.front().heights))
                    read += height;
                held.reset();
            });
        }
        // The document and its lease are gone. The reader has the only version.
        CHECK((measure_blocks() ==
               block_usage{start.blocks + ground_layers, start.bytes + ground_bytes, start.holders + ground_layers}));
        let_go.count_down();
        reader.join();
        CHECK(read == std::int64_t{25} * region_tiles);
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("HoldersComeAndGoOnTwoThreads") {
        const auto start = measure_blocks();
        {
            std::optional<heights_layer> shared(std::in_place, region_tiles, std::int16_t{3});
            std::latch ready{3};
            const auto hold = [&](heights_layer& own) {
                ready.arrive_and_wait();
                for (int i = 0; i < 100; ++i) {
                    const auto copy = own;
                    own = copy;
                }
            };
            std::vector<std::jthread> threads;
            threads.reserve(2);
            for (int i = 0; i < 2; ++i)
                threads.emplace_back([&hold, own = *shared]() mutable { hold(own); });
            ready.arrive_and_wait();
            shared.reset();
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("NoLayerStaysBehindAPatchThatPublishesNothing") {
        const auto start = measure_blocks();
        {
            region_patch patch;
            patch.put(ground(home));
            patch.put(ground(east));
            REQUIRE(patch.send() == KHAOZ_OK);
            const auto held = measure_blocks();
            const auto base = patch.generation();

            auto changed = ground(east);
            test::set_tile(changed.planes.front().heights, 7, 99);
            const auto rows = encode_region_rows(test::store_region(changed));
            changed.planes.clear();
            const auto left_alone = [&] {
                CHECK((measure_blocks() == held));
                CHECK(patch.generation() == base);
            };

            patch.clear();
            patch.put(east, rows);
            SUBCASE("refused, because a resident is missing") {
                CHECK(patch.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
                left_alone();
            }
            patch.put(ground(home));
            SUBCASE("refused after one body was staged") {
                manifest header = test::empty_world().header;
                header.regions.emplace().emplace_back(manifest_region{home.rx, home.rz, std::string("AbC")});
                const auto contradiction = encode_manifest_rows(header);
                const void* data = contradiction.data();
                patch.desc.header = static_cast<const std::uint8_t*>(data);
                patch.desc.header_bytes = static_cast<std::uint32_t>(contradiction.size());
                CHECK(patch.send() == KHAOZ_OK);
                CHECK(patch.refusal.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                left_alone();
            }
            SUBCASE("failed at each of its allocations") {
                std::size_t failures = 0;
                for (;; ++failures) {
                    CAPTURE(failures);
                    test::fail_allocation_after(failures);
                    const auto status = patch.send();
                    if (test::allocation_failure_pending())
                        break;
                    REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
                    REQUIRE((measure_blocks() == held));
                    REQUIRE(patch.generation() == base);
                }
                CHECK(failures > 2 * ground_layers);
                CHECK(patch.generation() == base + 1);
                CHECK((measure_blocks() == held));
                // No allocation met the last failure, so another patch has to.
                test::fail_allocation_after(0);
                const auto last = patch.send();
                CHECK(last == KHAOZ_ERROR_OUT_OF_MEMORY);
                CHECK_FALSE(test::allocation_failure_pending());
            }
        }
        CHECK((measure_blocks() == start));
    }

    TEST_CASE("BodiesAreComparedByWhatTheirRowsHold") {
        for (const auto& [name, lhs, rhs, same] : body_pairs()) {
            CAPTURE(name);
            CHECK(same_encoding(lhs, rhs) == same);
            const auto left = test::store_region(lhs), right = test::store_region(rhs);
            CHECK(same_region_rows(left, right) == same);
            CHECK(same_region_rows(right, left) == same);
        }
        document owner;
        owner.draft<region_block>(tile_key(region_kind, home), change_cause::edit) = test::store_region(ground(home));
        const auto published = owner.publish();
        const auto* body = find_region(*published, home);
        REQUIRE((body != nullptr && body->generation() != 0));
        CHECK(same_region_rows(*body, test::store_region(ground(home))));
    }

    TEST_CASE("ABodyWithoutRowsIsRefusedAsBefore") {
        for (const auto& [name, change] : broken_bodies()) {
            CAPTURE(name);
            const auto whole = rich_body();
            auto broken = whole;
            change(broken);
            // Another region as well, so a comparison that stops at the first difference would miss the fault.
            broken.coord.rx = 9;
            CHECK_THROWS_AS(static_cast<void>(same_encoding(broken, whole)), invalid_manifest_row);
            CHECK_THROWS_AS(static_cast<void>(same_region_rows(test::store_region(broken), test::store_region(whole))),
                            invalid_manifest_row);
            CHECK_THROWS_AS(static_cast<void>(same_region_rows(test::store_region(whole), test::store_region(broken))),
                            invalid_manifest_row);

            // Only a caller inside the library can store one. The next patch of its region then fails.
            region_patch patch;
            patch.put(ground(home));
            REQUIRE(patch.send() == KHAOZ_OK);
            const auto writer = patch.writer();
            auto& stored = writer->draft<region_block>(tile_key(region_kind, home), change_cause::edit);
            auto damaged = whole;
            damaged.coord = home;
            change(damaged);
            stored = test::store_region(std::move(damaged));
            patch.desc.expected_base = writer->publish()->generation();
            CHECK(patch.send() == KHAOZ_ERROR_INTERNAL);
            CHECK(patch.generation() == patch.desc.expected_base);
        }
        // What the rows hide outside the coverage has no say.
        auto quiet = rich_body();
        writable(quiet.objects.front()).archetype_id = std::string("\xff");
        quiet.objects_covered = false;
        const auto hidden = test::store_region(quiet);
        CHECK(same_region_rows(hidden, hidden));
        CHECK(same_encoding(quiet, quiet));
    }

    TEST_CASE("RowsThatNoBodyHasNeverReachAComparison") {
        const auto rows_of = [](std::uint32_t planes, std::uint8_t coverage) {
            row_codec::writer out;
            out.number(1, home.rx);
            out.number(2, home.rz);
            out.number(3, std::uint64_t{0});
            out.number(4, planes);
            for (std::uint32_t plane = 0; plane < planes; ++plane) {
                out.number(5, coverage);
                out.layer(6, std::optional<heights_layer>(std::in_place, region_tiles));
            }
            out.number(12, true);
            out.number(13, std::uint32_t{1});
            out.number(14, true);
            out.number(15, std::int64_t{1});
            out.string(16, std::string("oak"));
            for (const std::uint32_t field : {17U, 18U, 19U, 20U})
                out.number(field, std::int32_t{0});
            out.tags(21, std::nullopt);
            out.number(23, false);
            return out.finish();
        };
        region_patch patch;
        patch.put(home, rows_of(1, 1));
        REQUIRE(patch.send() == KHAOZ_OK);
        const auto base = patch.generation();
        const auto start = measure_blocks();
        auto bad_text = rows_of(1, 1);
        bad_text.at(bad_text.find("oak")) = '\xff';
        for (const auto& rows : {rows_of(0, 1), rows_of(1, 0x41), bad_text}) {
            patch.clear();
            patch.put(home, rows);
            CHECK(patch.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(patch.generation() == base);
            CHECK((measure_blocks() == start));
        }
    }

    TEST_CASE("AChangedCopyOfAFixtureLeavesItsSourceAlone") {
        const auto source = test::store_region(ground(home));
        auto copy = source;
        const auto& heights = required_row(source.planes.front().heights);
        CHECK(required_row(copy.planes.front().heights).data() == heights.data());
        test::set_tile(copy.planes.front().heights, 7, 99);
        test::change_layer(copy.planes.front().underlay, [](auto& keys) { keys.resize(2); });
        CHECK(required_row(copy.planes.front().heights).at(7) == 99);
        CHECK(required_row(copy.planes.front().underlay).size() == 2);
        CHECK(std::ranges::count(heights, 25) == static_cast<std::ptrdiff_t>(region_tiles));
        CHECK(required_row(source.planes.front().underlay).size() == region_tiles);
    }
}
