#include "map_plant_ground_case.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "worlddata/terrain/cover.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cmath>
#include <memory>
#include <memory_resource>
#include <numbers>

namespace map_plant_tests {
namespace {

constexpr std::array<std::string_view, 3> floor_names{"floor", "a-floor", "z-floor"};
constexpr std::array<std::string_view, 2> paint_names{"paint-b", "paint-a"};
constexpr std::array<map::lattice_unit, 5> cell_units{{{1, 1}, {1, 2}, {3, 2}, {2, 1}, {1, 1}}};
constexpr std::array<map::lattice_unit, 3> height_units{{{1, 100}, {1, 8}, {1, 50}}};

constexpr std::array<std::string_view, 28> space_faults{"",
                                                        "floor-hole",
                                                        "equal-floor",
                                                        "missing-space",
                                                        "alias-chain",
                                                        "competing",
                                                        "seam-tie",
                                                        "independent-tie",
                                                        "parent-cycle",
                                                        "broken-parent",
                                                        "child-cave",
                                                        "nested-room",
                                                        "concave-room",
                                                        "room-hole",
                                                        "self-cross-room",
                                                        "wrong-parent",
                                                        "present-opening",
                                                        "portal-over-face-miss",
                                                        "chain-mid",
                                                        "chain-height",
                                                        "chain-top-height",
                                                        "chain-edge-unsourced",
                                                        "chain-authored-sourced",
                                                        "short-band",
                                                        "prism-precision",
                                                        "null-instance",
                                                        "missing-storey",
                                                        "pair-capacity"};
constexpr std::array<std::string_view, 6> space_bindings{"floor", "a-cave", "b-alias", "c-outside", "d-room", "floor"};

struct placing {
    std::int64_t slot_x;
    std::int64_t slot_z;
    std::int32_t column;
    std::int32_t row;
    std::int32_t across;
    std::int32_t across_side;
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
    span_of_cells cells(std::pair<std::int32_t, std::int32_t> slot) {
        const auto [beside, start] = slot;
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
        const auto corners = (static_cast<std::size_t>(x.count) + 1) * (static_cast<std::size_t>(z.count) + 1);
        const auto count = static_cast<std::size_t>(x.count) * static_cast<std::size_t>(z.count);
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
        const bool uniform = painted && dice.chance(2);
        const auto one = static_cast<std::uint16_t>(uniform ? 1 + dice.below(3) : 0);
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
            cell.flags = static_cast<std::uint8_t>((indoor ? 2U : 0U) | (no_draw ? 8U : 0U) | (feathered ? 16U : 0U));
            if (uniform) {
                cell.underlay = one;
                cell.overlay = 0;
                cell.flags = 0;
            }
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
                const auto x = cells({dx, at.column}), z = cells({dz, at.row});
                auto storage = ground(key, x, z, slope, legacy, false);
                if ((dx != 0 || dz != 0) && dice.chance(8)) {
                    of.reads_.push_back({key, map::surface_patch_status::missing, nullptr, {}});
                    continue;
                }
                keep(std::move(storage));
            }
    }

    void paint(std::string_view id, std::string_view target, map::ground_frame frame) {
        const auto priority = dice.below(2);
        const bool finer = dice.chance(3);
        if (finer) {
            auto& unit = frame.lattice.cell_unit_metres;
            unit = unit.numerator % 2 == 0 ? map::lattice_unit{unit.numerator / 2, unit.denominator}
                                           : map::lattice_unit{unit.numerator, unit.denominator * 2};
        }
        of.surfaces_.push_back({{id, frame, 2, 0, priority}, {}, {}, target});
        // A limits case also paints beside its own slot, so that a paint refusal can come before a budget.
        const auto dx = theme == ground_theme::limits ? -dice.below(2) : 0;
        const auto dz = theme == ground_theme::limits ? -dice.below(2) : 0;
        auto x = cells({dx, at.column}), z = cells({dz, at.row});
        auto slot_x = at.slot_x + dx, slot_z = at.slot_z + dz;
        if (finer) {
            const auto halve = [](std::int64_t& slot, span_of_cells& run) {
                const auto first = 2 * (slot * 64 + run.first);
                slot = map::floor_slot(first);
                run.first = static_cast<std::int32_t>(first - slot * 64);
                run.count = std::min(2 * run.count, 64 - run.first);
            };
            halve(slot_x, x);
            halve(slot_z, z);
        }
        keep(ground({id, slot_x, slot_z}, x, z, {0, 0, 0}, false, true));
    }

    /// Half of the regions stand in the cell of a candidate and have it as a corner, on the closed border.
    void region(std::string_view floor, const map::ground_frame& frame) {
        auto column = std::int64_t{0}, row = std::int64_t{0};
        std::optional<map::exact_xz> pinned;
        if (dice.chance(2)) {
            const auto& layer = of.layer_;
            const auto i = static_cast<std::int32_t>(layer.origin_x / layer.spacing) + dice.below(at.across_side + 1);
            const auto j = static_cast<std::int32_t>(layer.origin_z / layer.spacing) + dice.below(at.across_side + 1);
            const khaoz::fp::FpScope scope;
            const auto candidate =
                khaoz::worlddata::terrain::make_cover_candidate(scope, {i, j, layer.seed}, layer.spacing);
            const auto unit = frame.lattice.cell_unit_metres;
            const float size = static_cast<float>(unit.numerator) / static_cast<float>(unit.denominator);
            const bool flipped = frame.lattice.rows == map::row_direction::negative_z;
            column = static_cast<std::int64_t>(std::floor(candidate.world_x / size)) - at.slot_x * 64;
            row = static_cast<std::int64_t>(std::floor((flipped ? -candidate.world_z : candidate.world_z) / size)) -
                  at.slot_z * 64;
            pinned.emplace();
            REQUIRE(map::exact_value::from_single(candidate.world_x, pinned->x) == map::exact_status::ok);
            REQUIRE(map::exact_value::from_single(candidate.world_z, pinned->z) == map::exact_status::ok);
        } else {
            column = at.column + dice.below(at.across);
            row = at.row + dice.below(at.across);
        }
        column = std::clamp<std::int64_t>(column, 0, 63);
        row = std::clamp<std::int64_t>(row, 0, 63);
        const auto parent = static_cast<std::uint8_t>(dice.below(2));
        std::array<map::exact_xz, 3> corners{};
        for (auto& corner : corners) {
            const auto x = dice.below(5);
            const auto z = dice.below(5);
            REQUIRE(map::frame_world(frame, {4 * (at.slot_x * 64 + column) + x, 4 * (at.slot_z * 64 + row) + z, 4},
                                     corner) == map::exact_status::ok);
        }
        if (pinned)
            corners[0] = *pinned;
        map::paint_coverage material{};
        material.underlay = static_cast<std::uint16_t>(dice.below(4));
        material.overlay = static_cast<std::uint16_t>(dice.below(4));
        material.overlay_covers = dice.chance(2);
        of.polygons_.push_back(corners);
        of.regions_.push_back({floor,
                               {floor, at.slot_x, at.slot_z},
                               static_cast<std::int32_t>(row * 64 + column),
                               parent,
                               0,
                               0,
                               material,
                               of.polygons_.back()});
    }

    struct distribution_shape {
        float cell_size;
        std::int32_t across_side;
    };

    void layer(distribution_shape shape) {
        const auto [cell_size, across_side] = shape;
        at.across_side = across_side;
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

    /// Six flat cells that span most of the range which a pose may reach. The corner west of them is the first one past
    /// it, and only a normal asks for that corner, whose slot was never read.
    [[nodiscard]] map::space_pose past_the_halo(const map::ground_surface& floor) {
        constexpr int row = 10;
        const map::patch_key_view key{floor.id, at.slot_x, at.slot_z};
        auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 4096);
        auto* heights = storage->allocate<std::int32_t>(12);
        auto* cells = storage->allocate<map::surface_cell>(6);
        auto* presence = storage->allocate<std::uint64_t>(1);
        std::fill_n(heights, 12, 0);
        std::fill_n(cells, 6, map::surface_cell{1, 0, 0, 0, 0, 0});
        *presence = 63;
        storage->view = {key, {0, row, 2, 3}, {heights, 12}, {cells, 6}, {presence, 1}, {}, {}, {}};
        of.reads_.clear();
        of.patches_.clear();
        of.patches_.push_back(map::patch_storage::finish(std::move(storage)));
        of.reads_.push_back({key, map::surface_patch_status::present, &of.patches_.back(), {}});
        const auto& lattice = floor.frame.lattice;
        const double unit = static_cast<double>(lattice.cell_unit_metres.numerator) /
                            static_cast<double>(lattice.cell_unit_metres.denominator);
        const double scale = 600'000 / unit;
        const double middle = (static_cast<double>(at.slot_z * 64 + row) + 1.5) * unit *
                              (lattice.rows == map::row_direction::negative_z ? -1 : 1);
        return {-500'000 - scale * (static_cast<double>(at.slot_x * 64) * unit), 0, -(scale * middle), 0, scale};
    }

    /// A plant layer over one of the scenes of the prepared spaces.
    void make_spaces(int index, bool posed, plant_freeze freeze) {
        const auto number = static_cast<std::size_t>(index);
        const bool budget = theme == ground_theme::budget;
        of.fixture_ = std::make_unique<map_space_tests::prepared_fixture>(
            index,
            freeze == plant_freeze::shared ? std::string_view{"pose-ceiling-range"}
            : budget                       ? std::string_view{}
                                           : space_faults[number % space_faults.size()],
            std::nullopt, posed);
        of.effective = of.fixture_->view;
        const auto corner = of.fixture_->portal_points[0];
        const auto* floor = of.effective.surface("floor");
        REQUIRE(floor != nullptr);
        const bool flipped = floor->ground.frame.lattice.rows == map::row_direction::negative_z;
        of.layer_.origin_x = corner.x.to_single() + 0.5F + static_cast<float>(dice.below(16)) * 0.0625F;
        of.layer_.origin_z =
            corner.z.to_single() + (flipped ? -1.5F : 0.5F) + static_cast<float>(dice.below(4)) * 0.0625F;
        // The chunk and its read reach have to fit the scope, which often ends at the small patch of the scene.
        layer({0.03125F, 10 + dice.below(8)});
        // The scope of these scenes ends close to their patches, so a fade mostly refuses the whole chunk.
        of.layer_.edge_fade = dice.chance(8) ? 1.5F : 0.0F;
        auto bound = (number + number / space_faults.size()) % space_bindings.size();
        // Only every third scene has a room, and a few cases still ask for one that is not there.
        if (space_bindings[bound] == "d-room" && number % 3 != 0 && !dice.chance(4))
            bound = 3;
        of.layer_.support = {space_bindings[bound] == "floor" ? map::foliage::support_kind::surface
                                                              : map::foliage::support_kind::space,
                             space_bindings[bound]};
        of.layer_.support.reference_y = static_cast<float>(dice.below(5)) * 0.25F;
        of.layer_.support.search_below = dice.chance(2) ? 0.25F : 2.0F;
        of.layer_.support.search_above = dice.chance(2) ? 0.125F : 1.0F;
        if (dice.chance(8))
            of.view.limits.faces = dice.below(40);
        if (budget) {
            // Right of the first column, so only the portal band still needs that column's cells.
            const auto unit = floor->ground.frame.lattice.cell_unit_metres;
            const auto size = static_cast<float>(unit.numerator) / static_cast<float>(unit.denominator);
            of.layer_.origin_x = corner.x.to_single() + 2.5F * size + static_cast<float>(dice.below(4)) * 0.0625F;
            of.layer_.support = {map::foliage::support_kind::surface, "floor"};
            of.layer_.edge_fade = 0.0F;
            of.view.limits.faces = dice.below(40);
        }
        if (posed && index % 4 == 0) {
            const auto centre = of.fixture_->centres.front();
            of.layer_.origin_x = centre.x.to_single() - 0.25F;
            of.layer_.origin_z = centre.z.to_single() - 0.25F;
            of.layer_.support = {map::foliage::support_kind::space, "a-cave", 0.75F, 2.0F, 1.0F};
            of.layer_.edge_fade = 0;
        }
        for (const auto& surface : of.effective.surfaces)
            if (surface.ground.role == 0)
                of.declared_.push_back(surface.ground.id);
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
        // The limits cases stand near a slot corner, where the order of several patches shows.
        const auto reach = theme == ground_theme::limits ? 8 : 48;
        at.column = dice.below(reach) - 4;
        at.row = dice.below(reach) - 4;
        at.across = static_cast<std::int32_t>(side) * unit.denominator / unit.numerator + 1;
        const auto metres = [unit](std::int64_t cell) {
            return static_cast<float>(static_cast<double>(cell * unit.numerator) / unit.denominator);
        };
        const bool flipped = frames[0].lattice.rows == map::row_direction::negative_z;
        const float west = metres(at.slot_x * 64 + at.column);
        const float south = metres(at.slot_z * 64 + at.row);
        of.layer_.origin_x = west + static_cast<float>(dice.below(8)) * 0.125F;
        of.layer_.origin_z = (flipped ? -(south + side) : south) + static_cast<float>(dice.below(8)) * 0.125F;
        layer({cell_size, 4 + dice.below(8)});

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
        if (theme == ground_theme::paint || (theme == ground_theme::limits && dice.chance(2))) {
            const auto target = floor_names[static_cast<std::size_t>(bound)];
            const auto paints = dice.chance(4) ? 0 : 1 + dice.below(2);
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

ground_case::ground_case(ground_theme of, int index, bool posed, plant_freeze freeze) {
    maker made{*this, {0x67726f756e64ULL + static_cast<std::uint64_t>(of) * 0x100000001b3ULL, index}, of};
    view.effective = &effective;
    view.layer = &layer_;
    if (of == ground_theme::spaces || of == ground_theme::budget) {
        made.make_spaces(index, posed, freeze);
        view.densities = resident_;
        view.declared_floors = declared_;
        return;
    }
    made.make();
    if (posed) {
        const khaoz::fp::FpScope scope;
        const double centre_x = static_cast<double>(layer_.origin_x) + static_cast<double>(layer_.cell_size) * 16;
        const double centre_z = static_cast<double>(layer_.origin_z) + static_cast<double>(layer_.cell_size) * 16;
        const double yaw = of == ground_theme::legacy ? std::numbers::pi / 2 : 0.125;
        const double scale = index % 2 == 0 ? 0.75 : 1.125;
        const auto [sine, cosine] = map::yaw_sin_cos(scope, yaw);
        const auto x = centre_x * scale, z = centre_z * scale;
        for (auto& surface : surfaces_)
            if (surface.ground.role == 0 && (of != ground_theme::layered || surfaces_.size() == 1 || index % 2 != 0 ||
                                             surface.ground.id != layer_.support.id))
                surface.pose = map::space_pose{centre_x - (cosine * x + sine * z), 0.25,
                                               centre_z - (-sine * x + cosine * z), yaw, scale};
        effective.has_effective_context = true;
    }
    effective.lists_every_surface = freeze != plant_freeze::halo;
    if (freeze != plant_freeze::none) {
        const auto bound =
            std::ranges::find(surfaces_, layer_.support.id, [](const auto& row) { return row.ground.id; });
        REQUIRE(bound != surfaces_.end());
        bound->pose =
            freeze == plant_freeze::halo ? made.past_the_halo(bound->ground) : map::space_pose{0, 1'001'000, 0, 0, 1};
        effective.has_effective_context = true;
    }
    std::ranges::sort(surfaces_, [](const auto& a, const auto& b) { return a.ground.id < b.ground.id; });
    std::ranges::sort(reads_, [](const auto& a, const auto& b) { return map::key_compare(a.key, b.key) < 0; });
    effective.surfaces = surfaces_;
    effective.reads = reads_;
    view.densities = resident_;
    view.declared_floors = declared_;
    view.paint_regions = regions_;
}

} // namespace map_plant_tests
