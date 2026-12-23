#include "worlddata/tiles/water_mask.hpp"

#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <initializer_list>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void add_count(manifest_frame& rows, std::uint32_t id, std::size_t count) {
    rows.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(count)));
}

void add_product(manifest_frame& rows, const water_product& product) {
    add_count(rows, 1, product.rectangles.size());
    for (const auto& rectangle : product.rectangles) {
        rows.signed_word(2, rectangle.x);
        rows.signed_word(3, rectangle.z);
        rows.signed_word(4, rectangle.width);
        rows.signed_word(5, rectangle.height);
    }
    add_count(rows, 6, product.bodies.size());
    for (const auto& body : product.bodies) {
        CHECK(body.surface_y_metres == 0.0F);
        add_count(rows, 7, body.rectangle_offset);
        add_count(rows, 8, body.rectangle_count);
    }
}

} // namespace

void replay_water_mask(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 1);
    REQUIRE(inventory_member(step.entry, "operation").string() == "cover-mask");

    manifest_frame rows;
    for (auto masks = input.word(); masks != 0; --masks) {
        const auto width = integer(input), height = integer(input);
        std::vector<std::uint8_t> cells(static_cast<std::size_t>(width) * static_cast<std::size_t>(height));
        for (auto& cell : cells)
            cell = static_cast<std::uint8_t>(input.word());
        for (const auto mode : {mask_mode::rectangles, mask_mode::components})
            add_product(rows, cover_water_mask({cells, width, height}, mode));
    }
    input.end();
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
namespace test = khaoz::test;
using body_record = khaoz_tiles_water_body;
using rectangle_record = khaoz_tiles_water_rectangle;
using test::absent;
using test::all_zero;

constexpr std::uint8_t whole_mode = KHAOZ_TILES_MASK_RECTANGLES, body_mode = KHAOZ_TILES_MASK_COMPONENTS;

/// A mask and the descriptor that names it.
struct drawn_mask {
    std::vector<std::uint8_t> cells;
    khaoz_tiles_mask_desc desc{};

    /// Rows from z 0, with # for a covered cell.
    drawn_mask(std::initializer_list<std::string_view> rows) {
        for (const auto row : rows)
            for (const char cell : row)
                cells.push_back(cell == '#' ? 1 : 0);
        desc = {static_cast<std::uint32_t>(sizeof(desc)),
                KHAOZ_NATIVE_ABI_VERSION,
                nullptr,
                static_cast<std::uint32_t>(cells.size()),
                static_cast<std::int32_t>(rows.begin()->size()),
                static_cast<std::int32_t>(rows.size()),
                0};
    }
};

struct mask_room {
    std::uint32_t bodies, rectangles;
};

struct mask_read {
    khaoz_status status = KHAOZ_OK;
    std::vector<body_record> bodies;
    std::vector<rectangle_record> rectangles;
    khaoz_tiles_water_counts counts{};
    khaoz_tiles_refusal refusal{};

    [[nodiscard]] bool untouched(std::size_t body = 0, std::size_t rectangle = 0) const {
        const auto canary = [](std::byte value) { return value == std::byte{test::canary}; };
        return std::ranges::all_of(std::as_bytes(std::span(bodies).subspan(body)), canary) &&
               std::ranges::all_of(std::as_bytes(std::span(rectangles).subspan(rectangle)), canary);
    }
    [[nodiscard]] bool counted(const khaoz_tiles_water_counts& wanted) const {
        return test::same_bytes(counts, wanted) && all_zero(refusal);
    }
    [[nodiscard]] bool starts_with(const std::vector<body_record>& wanted_bodies,
                                   const std::vector<rectangle_record>& wanted_rectangles) const {
        const auto same = [](const auto& found, const auto& wanted) {
            return found.size() >= wanted.size() && std::ranges::equal(std::span(found).first(wanted.size()), wanted,
                                                                       [](const auto& left, const auto& right) {
                                                                           return test::same_bytes(left, right);
                                                                       });
        };
        return same(bodies, wanted_bodies) && same(rectangles, wanted_rectangles);
    }
};

mask_read cover(const drawn_mask& mask, std::uint8_t mode, mask_room room) {
    mask_read read;
    read.bodies.resize(room.bodies);
    read.rectangles.resize(room.rectangles);
    for (auto& body : read.bodies)
        test::dirty(body);
    for (auto& rectangle : read.rectangles)
        test::dirty(rectangle);
    test::dirty(read.counts, read.refusal);
    auto desc = mask.desc;
    desc.cells = mask.cells.data();
    const khaoz_tiles_water_buffers buffers{read.bodies.data(), read.rectangles.data(), room.bodies, room.rectangles};
    read.status = test::with_hostile_fp(
        [&] { return khaoz_tiles_water_mask_rectangles(&desc, mode, &buffers, &read.counts, &read.refusal); });
    return read;
}

/// Two bodies of three rectangles, whose second one starts in the last row.
drawn_mask slope() { return {".##.", "..#.", "#..."}; }
const std::vector<body_record>& slope_bodies() {
    static const std::vector<body_record> bodies{{0.0F, 0, 2, 0, {}}, {0.0F, 2, 1, 0, {}}};
    return bodies;
}
const std::vector<rectangle_record>& slope_rectangles() {
    static const std::vector<rectangle_record> rectangles{{1, 0, 2, 1}, {2, 1, 1, 1}, {0, 2, 1, 1}};
    return rectangles;
}

/// Where each argument of one call lies in an arena, and which records the call can clear.
struct mask_call {
    static constexpr mask_room room{2, 3};
    static constexpr std::size_t mask = 0, cells = 64, buffers = 96, bodies = 128, rectangles = 192, counts = 320,
                                 refusal = 384, bytes = 448;
    static constexpr std::size_t bodies_end = bodies + room.bodies * sizeof(body_record),
                                 rectangles_end = rectangles + room.rectangles * sizeof(rectangle_record),
                                 refusal_end = refusal + sizeof(khaoz_tiles_refusal);

    std::string_view name;
    std::size_t mask_at = mask, cells_at = cells, buffers_at = buffers, bodies_at = bodies, rectangles_at = rectangles,
                counts_at = counts, refusal_at = refusal;
    bool clears_counts = true, clears_refusal = true;
};

/// A call that is refused, or that fills both arrays from the slope mask, leaves every other byte alone.
void check_storage(const mask_call& tried, const drawn_mask& given, std::uint8_t mode, khaoz_status status) {
    using at = mask_call;
    CAPTURE(tried.name);
    test::arena storage(at::bytes);
    auto desc = given.desc;
    desc.cells = test::place_in<std::uint8_t>(storage, tried.cells_at);
    storage.put(at::mask, desc);
    for (std::size_t i = 0; i < given.cells.size(); ++i)
        storage.put(at::cells + i, given.cells[i]);
    storage.put(at::buffers, khaoz_tiles_water_buffers{test::place_in<body_record>(storage, tried.bodies_at),
                                                       test::place_in<rectangle_record>(storage, tried.rectangles_at),
                                                       at::room.bodies, at::room.rectangles});
    auto wanted = storage;
    if (tried.clears_counts)
        wanted.clear(tried.counts_at, sizeof(khaoz_tiles_water_counts));
    if (tried.clears_refusal)
        wanted.clear(tried.refusal_at, sizeof(khaoz_tiles_refusal));
    if (status == KHAOZ_OK) {
        for (std::size_t i = 0; i < slope_bodies().size(); ++i)
            wanted.put(at::bodies + i * sizeof(body_record), slope_bodies()[i]);
        for (std::size_t i = 0; i < slope_rectangles().size(); ++i)
            wanted.put(at::rectangles + i * sizeof(rectangle_record), slope_rectangles()[i]);
        wanted.put(at::counts, khaoz_tiles_water_counts{2, 2, 3, 3});
    }
    CHECK(khaoz_tiles_water_mask_rectangles(test::place_in<khaoz_tiles_mask_desc>(storage, tried.mask_at), mode,
                                            test::place_in<khaoz_tiles_water_buffers>(storage, tried.buffers_at),
                                            test::place_in<khaoz_tiles_water_counts>(storage, tried.counts_at),
                                            test::place_in<khaoz_tiles_refusal>(storage, tried.refusal_at)) == status);
    CHECK((storage.bytes() == wanted.bytes()));
}

} // namespace

TEST_SUITE("tiles_water_mask") {
    TEST_CASE("DiagonalOnlyContactLeavesTwoBodies") {
        const auto joined = cover({".#...", ".#...", ".#..."}, body_mode, {1, 1});
        CHECK(joined.status == KHAOZ_OK);
        CHECK(joined.counted({1, 1, 1, 1}));
        CHECK(joined.starts_with({{0.0F, 0, 1, 0, {}}}, {{1, 0, 1, 3}}));

        const auto apart = cover({".#...", ".#...", "..##."}, body_mode, {2, 2});
        CHECK(apart.status == KHAOZ_OK);
        CHECK(apart.counted({2, 2, 2, 2}));
        CHECK(apart.starts_with({{0.0F, 0, 1, 0, {}}, {0.0F, 1, 1, 0, {}}}, {{1, 0, 1, 2}, {2, 2, 2, 1}}));
    }

    TEST_CASE("MaskExportFillsBothArraysOrNeither") {
        for (const auto room : {mask_room{0, 0}, mask_room{0, 3}, mask_room{1, 3}, mask_room{2, 0}, mask_room{2, 2}}) {
            CAPTURE(room.bodies);
            CAPTURE(room.rectangles);
            const auto read = cover(slope(), body_mode, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK((read.counted({0, 2, 0, 3}) && read.untouched()));
        }
        const auto wide = cover(slope(), body_mode, {4, 5});
        CHECK(wide.status == KHAOZ_OK);
        CHECK(wide.counted({2, 2, 3, 3}));
        CHECK((wide.starts_with(slope_bodies(), slope_rectangles()) && wide.untouched(2, 3)));

        const auto whole = cover(slope(), whole_mode, {1, 3});
        CHECK(whole.status == KHAOZ_OK);
        CHECK(whole.counted({0, 0, 3, 3}));
        CHECK((whole.starts_with({}, slope_rectangles()) && whole.untouched(0, 3)));

        constexpr auto longest = std::numeric_limits<std::int32_t>::max();
        for (const auto mode : {whole_mode, body_mode})
            for (const auto width : {0, longest}) {
                CAPTURE(width);
                drawn_mask empty{""};
                empty.desc.width = width;
                empty.desc.height = longest - width;
                const auto read = cover(empty, mode, {0, 0});
                CHECK(read.status == KHAOZ_OK);
                CHECK(read.counted({}));
            }
    }

    TEST_CASE("MaskExportLeavesSharedStorageAloneAndClearsTheRest") {
        using at = mask_call;
        const auto refuse = [](mask_call tried) {
            check_storage(tried, slope(), body_mode, KHAOZ_ERROR_INVALID_ARGUMENT);
        };
        check_storage({"apart"}, slope(), body_mode, KHAOZ_OK);

        for (const auto place : {at::mask + 16, at::cells + 8, at::buffers + 16, at::bodies_end - 4,
                                 at::rectangles_end - 4, at::counts + 2, absent}) {
            CAPTURE(place);
            refuse({.name = "counts moved", .counts_at = place, .clears_counts = false});
        }
        for (const auto place : {at::mask + 24, at::cells + 8, at::buffers + 16, at::bodies_end - 8,
                                 at::rectangles_end - 8, at::refusal + 4, absent}) {
            CAPTURE(place);
            refuse({.name = "refusal moved", .refusal_at = place, .clears_refusal = false});
        }
        refuse({.name = "counts in the refusal",
                .counts_at = at::refusal_end - 4,
                .clears_counts = false,
                .clears_refusal = false});
        for (const auto place :
             {at::mask + 28, at::cells + 8, at::buffers + 20, at::rectangles, at::bodies + 2, absent}) {
            CAPTURE(place);
            refuse({.name = "bodies moved", .bodies_at = place});
        }
        for (const auto place :
             {at::mask + 28, at::cells + 8, at::buffers + 20, at::bodies_end - 4, at::rectangles + 2, absent}) {
            CAPTURE(place);
            refuse({.name = "rectangles moved", .rectangles_at = place});
        }
        for (const auto place : {at::mask + 4, absent}) {
            CAPTURE(place);
            refuse({.name = "mask moved", .mask_at = place});
        }
        refuse({.name = "no buffers", .buffers_at = absent});
        refuse({.name = "no cells", .cells_at = absent});

        const auto spoil = [](std::string_view name, auto change, khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT) {
            auto mask = slope();
            change(mask);
            check_storage({name}, mask, body_mode, status);
        };
        spoil("short descriptor", [](drawn_mask& mask) { --mask.desc.byte_size; });
        spoil("other ABI version", [](drawn_mask& mask) { ++mask.desc.abi_version; }, KHAOZ_ERROR_UNSUPPORTED);
        spoil("reserved word", [](drawn_mask& mask) { mask.desc.reserved = 1; });
        spoil("cell of 2", [](drawn_mask& mask) { mask.cells.back() = 2; });
        struct mask_axes {
            std::int32_t width, height;
        };
        const auto resize = [&](std::string_view name, mask_axes axes, std::uint32_t count) {
            spoil(name, [&](drawn_mask& mask) {
                mask.desc.cell_count = count;
                mask.desc.width = axes.width;
                mask.desc.height = axes.height;
            });
        };
        resize("a cell short", {4, 3}, 11);
        resize("two negative axes", {-4, -3}, 12);
        resize("negative width", {-4, 0}, 0);
        resize("negative height", {0, -3}, 0);
        resize("product past 32 bits", {65536, 65536}, 0);
        check_storage({"unknown mode"}, slope(), 2, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
