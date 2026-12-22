#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_map_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cfenv>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <deque>
#include <functional>
#include <memory>
#include <optional>
#include <ostream>
#include <string_view>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr region_coord east{3, 0}, north_west{-1, 2}, origin{0, 0}, added{-7, -7};
constexpr int canary = 0xa5;
constexpr std::uint16_t flag_canary = 0xa5a5;
constexpr std::int32_t key_canary = -7777;

template <class... Records> void dirty(Records&... records) { (std::memset(&records, canary, sizeof(records)), ...); }

template <class T> bool all_zero(const T& record) {
    const T empty{};
    return std::memcmp(&record, &empty, sizeof(T)) == 0;
}

/// Runs one export under upward rounding and flush to zero, which it has to leave as they were.
template <class Call> khaoz_status hostile(Call call) {
    const test::RestoreFpEnvironment restore;
    test::set_upward_with_flush();
    const auto before = test::observe_fp();
    const auto flags = test::seed_fp_exceptions();
    const auto status = call();
    CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
    const auto after = test::observe_fp();
    CHECK(after.rounding == before.rounding);
    CHECK(after.midpoint == before.midpoint);
    CHECK(after.subnormal_input == before.subnormal_input);
    CHECK(after.subnormal_output == before.subnormal_output);
    return status;
}

std::uint64_t head_generation(khaoz_worldstore_token writer) {
    test::RetainedLease lease;
    khaoz_worldstore_lease_info head{};
    REQUIRE(khaoz_worldstore_lease_current(writer, &head) == KHAOZ_OK);
    lease.token = head.lease;
    return head.generation;
}

void check_reason(const khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) {
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == reason);
    CHECK(refusal.scalar_presence == 0);
    CHECK(refusal.detail == 0);
}

struct patch_result {
    khaoz_status status;
    khaoz_tiles_publication_info info;
    khaoz_tiles_refusal refusal;
};

patch_result send_patch(khaoz_worldstore_token writer, const khaoz_tiles_map_patch& patch) {
    patch_result result;
    dirty(result);
    result.status =
        hostile([&] { return khaoz_tiles_patch_collision_map(writer, &patch, &result.info, &result.refusal); });
    return result;
}

void check_denied(const patch_result& result, khaoz_tiles_admission_reason reason) {
    CHECK(result.status == KHAOZ_OK);
    CHECK(all_zero(result.info));
    check_reason(result.refusal, reason);
}

struct map_room {
    std::uint32_t keys, flags;
};
constexpr map_room whole_map{3, 3 * 2 * 4096};

struct map_read {
    std::vector<khaoz_tiles_region_coord> keys;
    test::flag_list flags;
    khaoz_tiles_map_counts counts;
    khaoz_tiles_refusal refusal;
    khaoz_status status;

    [[nodiscard]] bool untouched() const {
        return std::ranges::all_of(keys,
                                   [](const auto& key) { return key.rx == key_canary && key.rz == key_canary; }) &&
               std::ranges::all_of(flags, [](auto bits) { return bits == flag_canary; });
    }
};

map_read read_room(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context, map_room room) {
    map_read result;
    result.keys.assign(room.keys, {key_canary, key_canary});
    result.flags.assign(room.flags, flag_canary);
    dirty(result.counts, result.refusal);
    const khaoz_tiles_map_buffers buffers{result.keys.data(), result.flags.data(), room.keys, room.flags};
    result.status =
        hostile([&] { return khaoz_tiles_read_map(lease, &context, &buffers, &result.counts, &result.refusal); });
    return result;
}

/// Sizing and filling share one admission, so both have to refuse.
void check_denied_read(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                       khaoz_tiles_admission_reason reason) {
    for (const auto room : {map_room{0, 0}, whole_map}) {
        CAPTURE(room.keys);
        const auto result = read_room(lease, context, room);
        CHECK(result.status == KHAOZ_OK);
        CHECK(all_zero(result.counts));
        CHECK(result.untouched());
        check_reason(result.refusal, reason);
    }
}

/// The storage of one call, where any two arguments can share bytes.
class arena {
  public:
    explicit arena(std::size_t size) : bytes_(size, std::byte{canary}) {}

    template <class T> [[nodiscard]] T* at(std::size_t offset) {
        void* place = &bytes_.at(offset);
        return static_cast<T*>(place);
    }
    template <class T> void put(std::size_t offset, const T& value) {
        REQUIRE(offset + sizeof(T) <= bytes_.size());
        std::memcpy(&bytes_.at(offset), &value, sizeof(T));
    }
    void clear(std::size_t offset, std::size_t count) {
        REQUIRE(offset + count <= bytes_.size());
        std::memset(&bytes_.at(offset), 0, count);
    }
    [[nodiscard]] const std::vector<std::byte>& bytes() const noexcept { return bytes_; }

  private:
    std::vector<std::byte> bytes_;
};

/// Two regions on one plane, whose last flag is the deepest value of the patch.
test::map_input one_plane_map() {
    return {{{east, test::flat(1, {{0, 2}})}, {north_west, test::flat(1, {{4095, 0xffff}})}}, {east, north_west}, 1};
}
constexpr std::size_t region_bytes = plane_tiles * sizeof(std::uint16_t);

template <class T> const T* misaligned(const T* data) {
    const void* bytes = data;
    const void* odd = std::next(static_cast<const std::byte*>(bytes));
    return static_cast<const T*>(odd);
}

} // namespace

TEST_SUITE("tiles_map_abi") {
    TEST_CASE("MapRejectsWorldAndReaderWriterSubstitution") {
        test::exported_map map, other;
        test::product_document world;
        const auto input = test::two_plane_map();
        map.publish(input);
        other.publish(input);
        const auto own = map.current();
        const auto foreign = other.current();
        const auto tiles_read = world.publish(test::empty_world());
        REQUIRE(foreign.snapshot->generation() == own.snapshot->generation());
        REQUIRE(tiles_read.snapshot->generation() == own.snapshot->generation());
        REQUIRE(tiles_read.context.expected_binding == 0);
        CHECK((test::copy_map(own.lease.token, own.context) == test::expected_copy(input)));

        check_denied_read(tiles_read.lease.token, tiles_read.context, KHAOZ_TILES_WRONG_FAMILY);
        check_denied_read(tiles_read.lease.token, own.context, KHAOZ_TILES_WRONG_FAMILY);
        auto context = own.context;
        context.expected_lineage = foreign.context.expected_lineage;
        check_denied_read(own.lease.token, context, KHAOZ_TILES_WRONG_LINEAGE);
        context = own.context;
        context.expected_binding = 1;
        check_denied_read(own.lease.token, context, KHAOZ_TILES_WRONG_BINDING);

        auto edited = input;
        edited.rows.front().flags = test::flat(2, {{5, 0x0100}});
        const test::map_request request(edited, map.last());
        for (const auto reader : {own.lease.token, own.context.expected_lineage}) {
            CAPTURE(reader);
            const auto result = send_patch(reader, request.patch);
            CHECK(result.status == KHAOZ_ERROR_WRONG_KIND);
            CHECK(all_zero(result.info));
            CHECK(all_zero(result.refusal));
            CHECK(head_generation(map.token()) == map.last().generation);
            CHECK(head_generation(other.token()) == other.last().generation);
        }
        REQUIRE(other.last().generation == map.last().generation);
        check_denied(send_patch(map.token(), test::map_request(edited, other.last()).patch), KHAOZ_TILES_WRONG_LINEAGE);
        map.publish(edited);
        const auto current = map.current();
        CHECK(current.context.expected_lineage == own.context.expected_lineage);
        CHECK((test::copy_map(current.lease.token, current.context) == test::expected_copy(edited)));
        CHECK((test::copy_map(own.lease.token, own.context) == test::expected_copy(input)));
    }

    TEST_CASE("NoConversionBetweenMapsAndWorldsChangesEitherDocument") {
        test::exported_map map;
        test::product_document world;
        const auto input = test::two_plane_map();
        map.publish(input);
        const auto stored = map.current();
        const auto tiles_read = world.publish(test::empty_world());

        khaoz_tiles_requirement residents{};
        residents.byte_size = static_cast<std::uint32_t>(sizeof(residents));
        residents.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        residents.operation = static_cast<std::uint8_t>(KHAOZ_TILES_RESIDENTS);
        khaoz_tiles_admission_result admitted{};
        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refusal{};
        residents.context = stored.context;
        dirty(admitted, refusal);
        CHECK(khaoz_tiles_check_admission(stored.lease.token, &residents, &admitted, &refusal) == KHAOZ_OK);
        CHECK(all_zero(admitted));
        check_reason(refusal, KHAOZ_TILES_WRONG_FAMILY);

        khaoz_tiles_patch_desc world_patch{};
        world_patch.byte_size = static_cast<std::uint32_t>(sizeof(world_patch));
        world_patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        world_patch.tag = static_cast<std::uint8_t>(KHAOZ_TILES_TRUSTED_LIVE);
        world_patch.lineage = map.last().lineage;
        world_patch.expected_base = map.last().generation;
        dirty(info, refusal);
        CHECK(khaoz_tiles_apply_patch(map.token(), &world_patch, &info, &refusal) == KHAOZ_OK);
        CHECK(all_zero(info));
        check_reason(refusal, KHAOZ_TILES_WRONG_FAMILY);

        constexpr std::string_view path = "world", json = R"({"formatVersion":1,"id":"w","regions":[]})";
        const auto bytes = [](std::string_view text) {
            const void* data = text.data();
            return static_cast<const std::uint8_t*>(data);
        };
        const khaoz_tiles_manifest_desc manifest{static_cast<std::uint32_t>(sizeof(manifest)),
                                                 KHAOZ_NATIVE_ABI_VERSION,
                                                 bytes(path),
                                                 bytes(json),
                                                 static_cast<std::uint32_t>(path.size()),
                                                 static_cast<std::uint32_t>(json.size()),
                                                 KHAOZ_TILES_ORIGINAL,
                                                 0};
        const test::OwnedWorldDocument fresh;
        CHECK(khaoz_tiles_read_manifest(fresh.token, &manifest, &info, &refusal) == KHAOZ_OK);
        CHECK(refusal.present == 0);
        dirty(info, refusal);
        CHECK(khaoz_tiles_read_manifest(map.token(), &manifest, &info, &refusal) == KHAOZ_OK);
        CHECK(all_zero(info));
        check_reason(refusal, KHAOZ_TILES_STALE_BASE);

        const khaoz_tiles_publication_info world_base{tiles_read.context.expected_lineage,
                                                      tiles_read.snapshot->generation(), 0, 0, 0};
        check_denied(send_patch(world.token(), test::map_request(input, world_base).patch), KHAOZ_TILES_WRONG_FAMILY);
        CHECK(head_generation(world.token()) == world_base.generation);
        residents.context = tiles_read.context;
        CHECK(khaoz_tiles_check_admission(tiles_read.lease.token, &residents, &admitted, &refusal) == KHAOZ_OK);
        CHECK(admitted.admitted == 1);

        CHECK(head_generation(map.token()) == map.last().generation);
        const auto first = map.last();
        auto edited = input;
        edited.rows.front().flags = test::flat(2);
        map.publish(edited);
        check_denied(send_patch(map.token(), test::map_request(input, first).patch), KHAOZ_TILES_STALE_BASE);
        const auto current = map.current();
        CHECK(head_generation(map.token()) == map.last().generation);
        CHECK((test::copy_map(current.lease.token, current.context) == test::expected_copy(edited)));
        CHECK((test::copy_map(stored.lease.token, stored.context) == test::expected_copy(input)));
    }

    TEST_CASE("AMapPatchLeavesSharedStorageAloneAndClearsTheRest") {
        constexpr std::size_t patch = 0, regions = 64, order = 192, info = 256, refusal = 320, first = 384,
                              last = first + region_bytes, size = last + region_bytes;
        constexpr std::size_t last_row = regions + sizeof(khaoz_tiles_map_region),
                              last_key = order + sizeof(khaoz_tiles_region_coord);
        struct attempt {
            std::string_view name;
            std::size_t info, refusal;
            bool clears_info, clears_refusal;
        };
        constexpr auto info_end = sizeof(khaoz_tiles_publication_info), refusal_end = sizeof(khaoz_tiles_refusal);
        const std::vector<attempt> attempts{
            {"info in the descriptor", patch + 8, refusal, false, true},
            {"info in the last region row", last_row, refusal, false, true},
            {"info in the last key", last_key, refusal, false, true},
            {"info in the first region's flags", last - info_end, refusal, false, true},
            {"info in the last region's flags", size - info_end, refusal, false, true},
            {"misaligned info", info + 4, refusal, false, true},
            {"refusal in the descriptor", info, patch + 8, true, false},
            {"refusal in the last region row", info, last_row, true, false},
            {"refusal in the last key", info, last_key, true, false},
            {"refusal in the first region's flags", info, last - refusal_end, true, false},
            {"refusal in the last region's flags", info, size - refusal_end, true, false},
            {"misaligned refusal", info, refusal + 4, true, false},
            {"info and refusal together", refusal, refusal, false, false},
        };
        const auto input = one_plane_map();
        const test::map_request request(input, {});
        arena storage(size);
        const auto prepare = [&] {
            storage = arena(size);
            auto rows = request.regions;
            for (std::size_t i = 0; i < rows.size(); ++i) {
                const auto flags = first + i * region_bytes;
                std::memcpy(storage.at<std::byte>(flags), rows.at(i).flags, region_bytes);
                rows.at(i).flags = storage.at<std::uint16_t>(flags);
                storage.put(regions + i * sizeof(rows.at(i)), rows.at(i));
                storage.put(order + i * sizeof(khaoz_tiles_region_coord), request.order.at(i));
            }
            auto desc = request.patch;
            desc.regions = storage.at<khaoz_tiles_map_region>(regions);
            desc.order = storage.at<khaoz_tiles_region_coord>(order);
            storage.put(patch, desc);
        };
        const test::OwnedWorldDocument document;
        const auto run = [&](std::size_t info_at, std::size_t refusal_at) {
            return khaoz_tiles_patch_collision_map(document.token, storage.at<khaoz_tiles_map_patch>(patch),
                                                   storage.at<khaoz_tiles_publication_info>(info_at),
                                                   storage.at<khaoz_tiles_refusal>(refusal_at));
        };
        for (const auto& tried : attempts) {
            CAPTURE(tried.name);
            prepare();
            auto wanted = storage;
            if (tried.clears_info)
                wanted.clear(tried.info, sizeof(khaoz_tiles_publication_info));
            if (tried.clears_refusal)
                wanted.clear(tried.refusal, sizeof(khaoz_tiles_refusal));
            CHECK(run(tried.info, tried.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((storage.bytes() == wanted.bytes()));
            CHECK(head_generation(document.token) == 0);
        }
        prepare();
        CHECK(run(info, refusal) == KHAOZ_OK);
        const test::product_publication published(document.token, *storage.at<khaoz_tiles_publication_info>(info));
        CHECK((test::copy_map(published.lease.token, published.context) == test::expected_copy(input)));
    }

    TEST_CASE("AMapReadLeavesSharedStorageAloneAndClearsTheRest") {
        constexpr std::size_t context = 0, buffers = 64, counts = 128, refusal = 192, keys = 256, flags = 320,
                              size = flags + 2 * region_bytes;
        constexpr std::uint32_t every_flag = 2 * 4096;
        struct attempt {
            std::string_view name;
            std::size_t counts, refusal, keys, flags;
            std::uint32_t flag_room;
            bool clears_counts, clears_refusal;
        };
        constexpr std::size_t last_counts = size - sizeof(khaoz_tiles_map_counts),
                              last_refusal = size - sizeof(khaoz_tiles_refusal);
        // A few flags fit inside a record, and an overlap has to win over the capacity they leave short.
        const std::vector<attempt> attempts{
            {"counts in the context", context + 4, refusal, keys, flags, every_flag, false, true},
            {"counts in the descriptor", buffers + 4, refusal, keys, flags, every_flag, false, true},
            {"counts in the last key", keys + 8, refusal, keys, flags, every_flag, false, true},
            {"counts in the last flags", last_counts, refusal, keys, flags, every_flag, false, true},
            {"misaligned counts", counts + 2, refusal, keys, flags, every_flag, false, true},
            {"refusal in the context", counts, context + 8, keys, flags, every_flag, true, false},
            {"refusal in the descriptor", counts, buffers + 8, keys, flags, every_flag, true, false},
            {"refusal in the last key", counts, keys + 8, keys, flags, every_flag, true, false},
            {"refusal in the last flags", counts, last_refusal, keys, flags, every_flag, true, false},
            {"misaligned refusal", counts, refusal + 4, keys, flags, every_flag, true, false},
            {"counts and refusal together", refusal, refusal, keys, flags, every_flag, false, false},
            {"keys in the context", counts, refusal, context + 8, flags, every_flag, true, true},
            {"keys in the descriptor", counts, refusal, buffers + 8, flags, every_flag, true, true},
            {"misaligned keys", counts, refusal, keys + 2, flags, every_flag, true, true},
            {"flags in the context", counts, refusal, keys, context + 16, 4, true, true},
            {"flags in the descriptor", counts, refusal, keys, buffers + 16, 4, true, true},
            {"flags in the last key", counts, refusal, keys, keys + 8, 4, true, true},
            {"misaligned flags", counts, refusal, keys, flags + 1, 4, true, true},
        };
        test::exported_map map;
        const auto input = one_plane_map();
        map.publish(input);
        const auto held = map.current();
        arena storage(size);
        const auto prepare = [&](std::size_t keys_at, std::size_t flags_at, std::uint32_t flag_room) {
            storage = arena(size);
            storage.put(context, held.context);
            storage.put(buffers, khaoz_tiles_map_buffers{storage.at<khaoz_tiles_region_coord>(keys_at),
                                                         storage.at<std::uint16_t>(flags_at), 2, flag_room});
        };
        const auto run = [&](std::size_t counts_at, std::size_t refusal_at) {
            return khaoz_tiles_read_map(held.lease.token, storage.at<khaoz_tiles_read_context>(context),
                                        storage.at<khaoz_tiles_map_buffers>(buffers),
                                        storage.at<khaoz_tiles_map_counts>(counts_at),
                                        storage.at<khaoz_tiles_refusal>(refusal_at));
        };
        for (const auto& tried : attempts) {
            CAPTURE(tried.name);
            prepare(tried.keys, tried.flags, tried.flag_room);
            auto wanted = storage;
            if (tried.clears_counts)
                wanted.clear(tried.counts, sizeof(khaoz_tiles_map_counts));
            if (tried.clears_refusal)
                wanted.clear(tried.refusal, sizeof(khaoz_tiles_refusal));
            CHECK(run(tried.counts, tried.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((storage.bytes() == wanted.bytes()));
        }
        prepare(keys, flags, every_flag);
        auto wanted = storage;
        CHECK(run(counts, refusal) == KHAOZ_OK);
        wanted.put(counts, khaoz_tiles_map_counts{1, 2, 2, every_flag, every_flag});
        wanted.clear(refusal, sizeof(khaoz_tiles_refusal));
        wanted.put(keys, khaoz_tiles_region_coord{east.rx, east.rz});
        wanted.put(keys + 8, khaoz_tiles_region_coord{north_west.rx, north_west.rz});
        std::memcpy(wanted.at<std::byte>(flags), test::expected_copy(input).flags.data(), 2 * region_bytes);
        CHECK((storage.bytes() == wanted.bytes()));
    }

    TEST_CASE("AShortKeyOrFlagArrayReportsBothSizesAndFillsNothing") {
        test::exported_map map;
        const auto input = test::two_plane_map();
        map.publish(input);
        const auto held = map.current();
        for (const auto room : {map_room{0, 0}, map_room{whole_map.keys - 1, whole_map.flags},
                                map_room{whole_map.keys, whole_map.flags - 1}}) {
            CAPTURE(room.keys);
            CAPTURE(room.flags);
            const auto result = read_room(held.lease.token, held.context, room);
            CHECK(result.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(result.counts.plane_count == 2);
            CHECK(result.counts.keys_required == whole_map.keys);
            CHECK(result.counts.flags_required == whole_map.flags);
            CHECK(result.counts.keys_written == 0);
            CHECK(result.counts.flags_written == 0);
            CHECK(all_zero(result.refusal));
            CHECK(result.untouched());
        }
        const auto wide = read_room(held.lease.token, held.context, {whole_map.keys + 1, whole_map.flags + 1});
        CHECK(wide.status == KHAOZ_OK);
        CHECK(wide.counts.keys_written == whole_map.keys);
        CHECK(wide.counts.flags_written == whole_map.flags);
        CHECK(wide.keys.back().rx == key_canary);
        CHECK(wide.flags.back() == flag_canary);

        test::exported_map blank;
        blank.publish({{}, {}, 4});
        const auto empty = blank.current();
        const auto nothing = read_room(empty.lease.token, empty.context, {0, 0});
        CHECK(nothing.status == KHAOZ_OK);
        CHECK(nothing.counts.plane_count == 4);
        CHECK(nothing.counts.keys_required == 0);
        CHECK(nothing.counts.flags_required == 0);
    }

    TEST_CASE("AMalformedMapCallClearsItsOutputsAndChangesNothing") {
        const auto base = test::two_plane_map();
        const auto edited = test::flat(2, {{9, 0x0040}});
        const test::map_input next{{{east, std::nullopt}, {north_west, edited}}, {north_west, origin}, 2};
        struct fault {
            std::string_view name;
            std::function<void(test::map_request&)> apply;
            khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
        };
        // The first row removes a region and the last one writes a region.
        const std::vector<fault> faults{
            {"descriptor size", [](auto& request) { --request.patch.byte_size; }},
            {"descriptor version", [](auto& request) { ++request.patch.abi_version; }, KHAOZ_ERROR_UNSUPPORTED},
            {"descriptor reserved value", [](auto& request) { request.patch.reserved = 1; }},
            {"null rows", [](auto& request) { request.patch.regions = nullptr; }},
            {"misaligned rows", [](auto& request) { request.patch.regions = misaligned(request.patch.regions); }},
            {"null order", [](auto& request) { request.patch.order = nullptr; }},
            {"misaligned order", [](auto& request) { request.patch.order = misaligned(request.patch.order); }},
            {"region to keep",
             [](auto& request) { request.regions.back().action = static_cast<std::uint8_t>(KHAOZ_TILES_KEEP); }},
            {"unknown action", [](auto& request) { request.regions.back().action = 3; }},
            {"region reserved byte", [](auto& request) { request.regions.back().reserved[2] = 1; }},
            {"removal with flags", [](auto& request) { request.regions.front().flags = request.regions.back().flags; }},
            {"removal with a count", [](auto& request) { request.regions.front().flag_count = 1; }},
            {"null flags", [](auto& request) { request.regions.back().flags = nullptr; }},
            {"misaligned flags",
             [](auto& request) { request.regions.back().flags = misaligned(request.regions.back().flags); }},
            {"one flag short", [](auto& request) { --request.regions.back().flag_count; }},
            {"one key short", [](auto& request) { --request.patch.order_count; }},
            {"another plane count", [](auto& request) { request.patch.plane_count = 1; }},
        };
        auto map = std::make_unique<test::exported_map>();
        map->publish(base);
        for (const auto& malformed : faults) {
            CAPTURE(malformed.name);
            test::map_request request(next, map->last());
            malformed.apply(request);
            const auto result = send_patch(map->token(), request.patch);
            CHECK(result.status == malformed.status);
            CHECK(all_zero(result.info));
            CHECK(all_zero(result.refusal));
            CHECK(head_generation(map->token()) == map->last().generation);
        }
        map->publish(next);
        const test::map_request later(next, map->last());

        auto held = map->current();
        CHECK((test::copy_map(held.lease.token, held.context) ==
               test::expected_copy({{{north_west, edited}, {origin, base.rows.back().flags}}, next.order, 2})));
        const auto check_read = [&](khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                                    khaoz_status status) {
            const auto result = read_room(lease, context, whole_map);
            CHECK(result.status == status);
            CHECK(all_zero(result.counts));
            CHECK(all_zero(result.refusal));
            CHECK(result.untouched());
        };
        auto context = held.context;
        --context.byte_size;
        check_read(held.lease.token, context, KHAOZ_ERROR_INVALID_ARGUMENT);
        context = held.context;
        ++context.abi_version;
        check_read(held.lease.token, context, KHAOZ_ERROR_UNSUPPORTED);
        check_read(map->token(), held.context, KHAOZ_ERROR_WRONG_KIND);
        const auto lease = held.lease.token;
        REQUIRE(held.lease.release() == KHAOZ_OK);
        check_read(lease, held.context, KHAOZ_ERROR_STALE_HANDLE);

        const auto writer = map->token();
        map.reset();
        const auto dead = send_patch(writer, later.patch);
        CHECK(dead.status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(all_zero(dead.info));
        CHECK(all_zero(dead.refusal));
    }

    TEST_CASE("RetainedMapReadsOutliveLaterPatchesAndTheirDocument") {
        auto map = std::make_unique<test::exported_map>();
        std::deque<test::product_publication> held;
        const auto publish = [&](const test::map_input& input) {
            map->publish(input);
            // Only the lease may keep the version alive.
            held.emplace_back(map->token(), map->last()).snapshot.reset();
        };
        auto whole = test::two_plane_map();
        std::vector<test::map_copy> wanted{test::expected_copy(whole)};
        publish(whole);
        const auto sized = read_room(held.front().lease.token, held.front().context, {0, 0});

        whole.order = {origin, east, north_west};
        wanted.push_back(test::expected_copy(whole));
        publish({{}, whole.order, 2});

        const auto fresh = test::flat(2, {{4096, 0x1234}});
        whole.rows.push_back({added, fresh});
        whole.order = {origin, added, north_west};
        wanted.push_back(test::expected_copy(whole));
        publish({{{east, std::nullopt}, {added, fresh}}, whole.order, 2});

        map.reset();
        for (std::size_t i = 0; i < wanted.size(); ++i) {
            CAPTURE(i);
            CHECK((test::copy_map(held.at(i).lease.token, held.at(i).context) == wanted.at(i)));
        }
        const auto filled = read_room(held.front().lease.token, held.front().context,
                                      {sized.counts.keys_required, sized.counts.flags_required});
        CHECK(filled.status == KHAOZ_OK);
        CHECK((filled.flags == wanted.front().flags));
    }
}
