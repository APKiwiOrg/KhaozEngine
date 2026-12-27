#include "map_plant_ground_case.hpp"

#include "map_ground_trace.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <memory>
#include <memory_resource>

namespace map_plant_tests {
namespace {

constexpr std::array<std::string_view, 3> floor_names{"floor", "a-floor", "z-floor"};
constexpr std::array<std::string_view, 2> paint_names{"paint-b", "paint-a"};
constexpr std::array<map::lattice_unit, 5> cell_units{{{1, 1}, {1, 2}, {3, 2}, {2, 1}, {1, 1}}};
constexpr std::array<map::lattice_unit, 3> height_units{{{1, 100}, {1, 8}, {1, 50}}};

struct placing {
    std::int64_t slot_x;
    std::int64_t slot_z;
    std::int32_t column;
    std::int32_t row;
    std::int32_t across;
};

struct span_of_cells {
    std::int32_t first;
    std::int32_t count;
};

} // namespace

struct ground_case::maker {
    ground_case& of;
    map_ground_tests::random_source dice;
    ground_theme theme;
    placing at{};

    /// The columns or rows of a patch in the slot beside, below or at the chunk's.
    span_of_cells cells(std::int32_t beside, std::int32_t start) {
        if (beside < 0) {
            const auto count = 1 + dice.below(12);
            return {64 - count, count};
        }
        if (beside > 0)
            return {0, 1 + dice.below(20)};
        const auto pad = dice.below(8) - 2;
        const auto first = std::clamp(start - pad, 0, 63);
        const auto last = std::clamp(start + at.across + pad, first + 1, 64);
        return {first, last - first};
    }

    std::unique_ptr<map::patch_storage> ground(map::patch_key_view key, span_of_cells x, span_of_cells z,
                                               std::array<std::int32_t, 3> slope, bool legacy, bool painted) {
        auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 8192);
        const auto corners = static_cast<std::size_t>((x.count + 1) * (z.count + 1));
        const auto count = static_cast<std::size_t>(x.count * z.count);
        auto* heights = storage->allocate<std::int32_t>(corners);
        const auto noise = dice.chance(3) ? 1 : 1 + dice.below(40);
        std::size_t next = 0;
        for (std::int32_t j = 0; j <= z.count; ++j)
            for (std::int32_t i = 0; i <= x.count; ++i) {
                const auto column = (key.slot_x - at.slot_x) * 64 + x.first + i;
                const auto row = (key.slot_z - at.slot_z) * 64 + z.first + j;
                heights[next++] =
                    static_cast<std::int32_t>(slope[0] + slope[1] * column + slope[2] * row) + dice.below(noise);
            }
        auto* cells = storage->allocate<map::surface_cell>(count);
        for (std::size_t i = 0; i < count; ++i) {
            map::surface_cell cell{};
            cell.underlay = static_cast<std::uint16_t>(dice.chance(10) ? 0 : 1 + dice.below(3));
            cell.overlay = static_cast<std::uint16_t>(dice.chance(painted ? 12 : 3) ? 1 + dice.below(3) : 0);
            cell.cut = static_cast<std::uint8_t>(dice.below(4));
            cell.rotation = static_cast<std::uint8_t>(dice.below(4));
            if (dice.chance(12))
                cell.topology =
                    static_cast<std::uint8_t>(cell.cut == 1 ? (cell.rotation % 2 == 0 ? 1 : 2) : 1 + dice.below(2));
            const bool indoor = dice.chance(6);
            const bool no_draw = legacy && dice.chance(6);
            const bool feathered = dice.chance(10);
            cell.flags = static_cast<std::uint8_t>((indoor ? 2 : 0) | (no_draw ? 8 : 0) | (feathered ? 16 : 0));
            cells[i] = cell;
        }
        const auto words = (count + 63) / 64;
        auto* presence = storage->allocate<std::uint64_t>(words);
        std::fill_n(presence, words, std::uint64_t{0});
        for (std::size_t i = 0; i < count; ++i)
            if (!dice.chance(12))
                presence[i / 64] |= std::uint64_t{1} << (i % 64);
        storage->view = {
            key, {x.first, z.first, x.count, z.count}, {heights, corners}, {cells, count}, {presence, words}, {}, {},
            {}};
        return storage;
    }

    void keep(std::unique_ptr<map::patch_storage> storage) {
        const auto key = storage->view.key;
        of.patches_.push_back(map::patch_storage::finish(std::move(storage)));
        of.reads_.push_back({key, map::surface_patch_status::present, &of.patches_.back(), {}});
    }

    /// The patches of one floor around the chunk, with holes where a slot is left out or is not there.
    void floor(std::string_view id, bool legacy) {
        const std::array<std::int32_t, 3> slope{dice.below(200) - 100, dice.below(21) - 10, dice.below(21) - 10};
        for (std::int32_t dz = -1; dz <= 1; ++dz)
            for (std::int32_t dx = -1; dx <= 1; ++dx) {
                const bool wanted = (dx == 0 || (dx < 0 ? at.column < 3 : at.column + at.across > 63)) &&
                                    (dz == 0 || (dz < 0 ? at.row < 3 : at.row + at.across > 63));
                if (dx == 0 && dz == 0 ? dice.chance(20) : wanted ? dice.chance(4) : !dice.chance(10))
                    continue;
                const map::patch_key_view key{id, at.slot_x + dx, at.slot_z + dz};
                const auto x = cells(dx, at.column), z = cells(dz, at.row);
                auto storage = ground(key, x, z, slope, legacy, false);
                if ((dx != 0 || dz != 0) && dice.chance(8)) {
                    of.reads_.push_back({key, map::surface_patch_status::missing, nullptr, {}});
                    continue;
                }
                keep(std::move(storage));
            }
    }

    void paint(std::string_view id, std::string_view target, map::ground_frame frame) {
        const auto priority = dice.below(3);
        if (dice.chance(10)) {
            auto& unit = frame.lattice.cell_unit_metres;
            unit = unit.numerator % 2 == 0 ? map::lattice_unit{unit.numerator / 2, unit.denominator}
                                           : map::lattice_unit{unit.numerator, unit.denominator * 2};
        }
        of.surfaces_.push_back({{id, frame, 2, 0, priority}, {}, {}});
        of.targets_.push_back({id, target});
        const map::patch_key_view key{id, at.slot_x, at.slot_z};
        const auto x = cells(0, at.column), z = cells(0, at.row);
        keep(ground(key, x, z, {0, 0, 0}, false, true));
    }

    void region(std::string_view floor, const map::ground_frame& frame) {
        const auto column = std::clamp(at.column + dice.below(at.across), 0, 63);
        const auto row = std::clamp(at.row + dice.below(at.across), 0, 63);
        const auto parent = static_cast<std::uint8_t>(dice.below(2));
        std::array<map::exact_xz, 3> corners{};
        for (auto& corner : corners) {
            const auto x = dice.below(5);
            const auto z = dice.below(5);
            REQUIRE(map::frame_world(frame, {4 * (at.slot_x * 64 + column) + x, 4 * (at.slot_z * 64 + row) + z, 4},
                                     corner) == map::exact_status::ok);
        }
        map::paint_coverage material{};
        material.underlay = static_cast<std::uint16_t>(dice.below(4));
        material.overlay = static_cast<std::uint16_t>(dice.below(4));
        material.overlay_covers = dice.chance(2);
        of.polygons_.push_back(corners);
        of.regions_.push_back(
            {floor, {floor, at.slot_x, at.slot_z}, row * 64 + column, parent, 0, 0, material, of.polygons_.back()});
    }

    void layer(float cell_size, std::int32_t across_side) {
        auto& layer = of.layer_;
        const float side = 32.0F * cell_size;
        layer.cell_size = cell_size;
        layer.width = dice.chance(3) ? 1 + dice.below(40) : 33;
        layer.depth = dice.chance(3) ? 1 + dice.below(40) : 33;
        layer.spacing = side / static_cast<float>(across_side);
        layer.seed = static_cast<std::int32_t>(static_cast<std::uint32_t>(dice.next()));
        of.samples_.reserve(4);
        for (std::int32_t z = 0; z < 2; ++z)
            for (std::int32_t x = 0; x < 2; ++x) {
                if (dice.chance(8))
                    continue;
                auto& samples = of.samples_.emplace_back();
                for (auto& byte : samples) {
                    const auto kind = dice.below(4);
                    byte = static_cast<std::byte>(kind == 0 ? 0 : kind == 1 ? 255 : dice.below(256));
                }
                layer.chunks.push_back({{x, z}, {}, layer.chunks.size()});
                of.resident_.push_back(&samples);
            }
        layer.sampling = {"legacy-tile", 1, static_cast<float>(dice.below(21) - 10) * 0.25F};
        for (std::uint16_t id = 1; id <= 3; ++id) {
            const auto kind =
                dice.chance(6) ? map::foliage::material_kind::water : map::foliage::material_kind::ordinary;
            layer.materials.push_back({id, "ground", kind});
        }
        if (dice.chance(8))
            layer.materials.push_back({2, "ground", map::foliage::material_kind::water});
        if (dice.chance(3))
            for (std::uint16_t id = 1; id <= 3; ++id)
                if (!dice.chance(3))
                    layer.allowed_materials.push_back(id);
        layer.exclude_indoors = dice.chance(2);
        layer.edge_fade = dice.chance(2) ? 1.5F : 0.0F;
    }

    void make() {
        const bool legacy = theme == ground_theme::legacy;
        const float cell_size = dice.chance(2) ? 0.25F : 0.5F;
        const float side = 32.0F * cell_size;
        const auto floors = theme == ground_theme::layered ? 1 + dice.below(3) : 1;
        std::array<map::ground_frame, 3> frames{};
        for (auto& frame : frames) {
            const auto cell = cell_units[static_cast<std::size_t>(dice.below(5))];
            const auto height = height_units[static_cast<std::size_t>(dice.below(3))];
            const auto rows = dice.chance(2) ? map::row_direction::negative_z : map::row_direction::positive_z;
            frame = legacy ? map::imported_metre_centimetre : map::ground_frame{{cell, height, rows}, 0};
        }
        const auto unit = frames[0].lattice.cell_unit_metres;
        at.slot_x = dice.below(5) - 2;
        at.slot_z = dice.below(5) - 2;
        at.column = dice.below(48) - 4;
        at.row = dice.below(48) - 4;
        at.across = static_cast<std::int32_t>(side) * unit.denominator / unit.numerator + 1;
        const auto metres = [unit](std::int64_t cell) {
            return static_cast<float>(static_cast<double>(cell * unit.numerator) / unit.denominator);
        };
        const bool flipped = frames[0].lattice.rows == map::row_direction::negative_z;
        const float west = metres(at.slot_x * 64 + at.column);
        const float south = metres(at.slot_z * 64 + at.row);
        of.layer_.origin_x = west + static_cast<float>(dice.below(8)) * 0.125F;
        of.layer_.origin_z = (flipped ? -(south + side) : south) + static_cast<float>(dice.below(8)) * 0.125F;
        layer(cell_size, 4 + dice.below(8));

        of.patches_.reserve(32);
        of.polygons_.reserve(40);
        const auto bound = dice.below(floors);
        const bool absent = theme == ground_theme::layered && dice.chance(8);
        of.layer_.support = {map::foliage::support_kind::surface,
                             absent ? std::string_view{"missing-floor"} : floor_names[static_cast<std::size_t>(bound)]};
        for (std::int32_t i = 0; i < floors; ++i) {
            const auto id = floor_names[static_cast<std::size_t>(i)];
            of.surfaces_.push_back(
                {{id, frames[static_cast<std::size_t>(i)], 0, static_cast<std::uint8_t>(legacy), 0}, {}, {}});
            of.declared_.push_back(id);
            floor(id, legacy);
        }
        if (theme == ground_theme::paint) {
            const auto target = floor_names[static_cast<std::size_t>(bound)];
            const auto paints = dice.below(3);
            for (std::int32_t i = 0; i < paints; ++i)
                paint(paint_names[static_cast<std::size_t>(i)], target, frames[static_cast<std::size_t>(bound)]);
            const auto regions = dice.below(40);
            for (std::int32_t i = 0; i < regions; ++i)
                region(target, frames[static_cast<std::size_t>(bound)]);
        }
        if (theme == ground_theme::limits) {
            of.view.limits.faces = dice.below(3000);
            if (dice.chance(12))
                of.view.limits.prepare_scopes = 0;
        }
        of.effective.has_effective_context = dice.chance(2);
    }
};

ground_case::ground_case(ground_theme of, int index) {
    maker made{*this, {0x67726f756e64ULL + static_cast<std::uint64_t>(of) * 0x100000001b3ULL, index}, of};
    made.make();
    std::ranges::sort(surfaces_, [](const auto& a, const auto& b) { return a.ground.id < b.ground.id; });
    std::ranges::sort(reads_, [](const auto& a, const auto& b) { return map::key_compare(a.key, b.key) < 0; });
    effective.surfaces = surfaces_;
    effective.reads = reads_;
    effective.lists_every_surface = true;
    view.effective = &effective;
    view.layer = &layer_;
    view.densities = resident_;
    view.declared_floors = declared_;
    view.paint_targets = targets_;
    view.paint_regions = regions_;
}

} // namespace map_plant_tests
