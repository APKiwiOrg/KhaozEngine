#pragma once

#include "worlddata/map/membership_work_limit.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/roof_evaluation.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <fstream>
#include <initializer_list>
#include <memory>
#include <memory_resource>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_space_tests {

namespace map = khaoz::worlddata::map;

/// A small scene in which one kind of thing stands many times. The managed twin is MapRoomGrowthScene.cs.
class room_growth_scene {
  public:
    room_growth_scene(std::string_view thing, int count) {
        view_.scope.limits.record_reads = 4096;
        view_.scope.limits.inspected_faces = 65'536;
        view_.witness.complete = true;
        view_.has_effective_context = true;
        view_.lists_every_surface = true;
        home_.records.push_back({"cave", space(map::space_kind::cave)});
        surface("floor", unit);
        if (thing != "limited" && thing != "room-window")
            footprint("a", home, open_top, open_top);
        grow(thing, count);
        finish();
    }
    room_growth_scene(const room_growth_scene&) = delete;

    [[nodiscard]] map::roof_scene scene() const { return {view_, {roofs_, groups_, links_}, {}, true, false}; }

  private:
    struct patch {
        map::patch_key_view key;
        int width, depth;
        map::surface_cell cell{1, 0, 0, 0, 0, 0};
        bool present = true;
        int edge_segments = 0;
        std::vector<map::topology_record> records{};
    };

    static constexpr map::ground_frame unit{{{1, 1}, {1, 100}, map::row_direction::negative_z}};
    static constexpr map::ground_frame wide{{{4096, 1}, {1, 100}, map::row_direction::negative_z}};
    static constexpr map::patch_key_view home{"floor", 0, 0};
    static constexpr map::bound_ref open_top{map::bound_kind::open_top, {}, {}};
    static constexpr map::bound_ref floor_bound{map::bound_kind::support_floor, "floor", {}};
    static constexpr map::space_pose placed{100.1, 0, -200.2, 0.3, 1.1};

    void grow(std::string_view thing, int count) {
        const bool raised = thing.ends_with("raised"), posed = thing.starts_with("posed"), charts = thing == "charts";
        if (thing == "patches") {
            footprint("ground", home, floor_bound, open_top);
            for (int i = 0; i < count; ++i)
                patches_.push_back({{"floor", 128 + i, 128}, 1, 1});
        } else if (thing == "touched") {
            tiles(unit, false, false);
            for (int i = 0; i < count; ++i)
                patches_.push_back({{"tiles", i % 64, i / 64}, 1, 1});
        } else if (thing == "cells" || thing == "raised" || thing == "posed" || thing == "posed-raised" || charts) {
            tiles(charts ? map::imported_metre_centimetre : unit, raised, charts);
            const auto flags = static_cast<std::uint8_t>(raised ? 2 : charts ? map::cell_no_draw : 0);
            patches_.push_back({{"tiles", 0, 0}, 64, count / 64, {1, 0, 0, 0, flags, 0}});
            if (posed || charts)
                find_surface("tiles").pose = placed;
        } else if (thing == "faces") {
            footprint("ground", home, floor_bound, open_top);
            home_.edge_segments = count;
        } else if (thing == "footprints" || thing == "bounds") {
            for (int i = 0; i < count; ++i)
                footprint(name("f", i), home, thing == "bounds" ? floor_bound : open_top, open_top);
        } else if (thing == "slots") {
            surface("grid", unit);
            footprint("slots", {"grid", 32, 32}, open_top, open_top, count);
        } else if (thing == "openings" || thing == "opened") {
            const bool many = thing == "openings";
            surface("ceiling", unit, 1);
            patch ceiling{{"ceiling", 0, 0}, 64, many ? 1 : count / 64};
            ceiling.present = false;
            for (int i = 0; i < (many ? count : 1); ++i)
                ceiling.records.push_back(
                    {name("o", i), map::horizontal_opening{ceiling.key, slots(many ? i % 64 : 0, many ? 1 : count)}});
            patches_.push_back(std::move(ceiling));
            if (!many) {
                surface("wide", wide);
                footprint("wide", {"wide", 0, 0}, floor_bound,
                          {map::bound_kind::horizontal_opening, {}, map::record_ref{name("o", 0), {"ceiling", 0, 0}}});
            }
        } else if (thing == "portals" || thing == "intervals") {
            const bool many = thing == "portals";
            chain("band", 1);
            for (int i = 0; i < (many ? count : 1); ++i)
                portal(many ? name("p", i) : "portal", "band", many ? 1 : count);
        } else if (thing == "bands") {
            for (int i = 0; i < count; ++i) {
                chain(name("b", i), 1);
                portal(name("p", i), name("b", i), 1);
            }
        } else if (thing == "segments") {
            chain("band", count);
            portal("portal", "band", 1);
        } else if (thing == "room-window") {
            door_window(count);
        } else if (thing == "rooms") {
            for (int i = 0; i < count; ++i)
                room(name("r", i), boxes(i, 1), {});
        } else if (thing == "rings") {
            room("room", boxes(0, count), {});
        } else if (thing == "corners" || thing == "posed-corners") {
            auto& ring = corners_.emplace_back();
            for (std::int64_t i = 0; i < count; ++i)
                ring.push_back({i, i * i, 1});
            rings_.emplace_back(ring);
            room("room", {}, rings_);
            posed_prism_ = posed;
        } else if (thing == "spaces") {
            for (int i = 0; i < count; ++i)
                home_.records.push_back({name("s", i), space(map::space_kind::cave)});
        } else if (thing == "links") {
            for (int i = 0; i < count; ++i)
                home_.records.push_back({name("l", i), map::vertical_link{ref("cave"), ref("cave"), {}, {}, {}}});
        } else if (thing == "surfaces") {
            for (int i = 0; i < count; ++i)
                surface(name("s", i), unit);
        } else if (thing == "storeys") {
            room("room", boxes(0, 1), {});
            for (int i = 0; i < count; ++i)
                storeys_.push_back({name("s", i), {}, 1});
        } else if (thing == "limited") {
            view_.scope.limits = {};
            view_.scope.limits.record_reads = 0;
            for (int i = 0; i <= map::max_membership_rooms; ++i)
                room(name("limited", i), boxes(0, 1), {});
            for (int i = 0; i < count; ++i) {
                surface(name("s", i), unit);
                patches_.push_back({{"floor", 128 + i, 128}, 1, 1});
            }
        } else if (thing == "roofs") {
            room("room", boxes(0, 1), {});
            for (int i = 0; i < count; ++i) {
                roofs_.push_back({"world", "placement", name("r", i)});
                groups_.push_back({name("g", i), {{"world", "record", "room"}}});
                links_.push_back({name("l", i),
                                  roofs_.back(),
                                  {{"world", "record", "room"}},
                                  {{"world", "roof-group", name("g", i)}},
                                  1.5F});
            }
        } else {
            throw std::invalid_argument("unknown thing");
        }
    }

    [[nodiscard]] std::string_view name(std::string_view kind, int index) {
        auto digits = std::to_string(index);
        digits.insert(0, 4 - digits.size(), '0');
        return names_.emplace_back(std::string(kind) + "-" + digits);
    }
    static map::record_ref ref(std::string_view id) { return {id, home}; }
    static map::lattice_vertex vertex(std::int64_t x) { return {"floor", {x, 0, 1}}; }
    static map::space_record space(map::space_kind kind, std::optional<map::record_ref> parent = {}) {
        return {kind, parent, {}, {}, {}, {}, {}};
    }

    [[nodiscard]] std::span<const std::int32_t> slots(int first, int count) {
        auto& made = slots_.emplace_back();
        for (int i = 0; i < count; ++i)
            made.push_back(first + i);
        return made;
    }
    [[nodiscard]] std::span<const map::water_rect> boxes(std::int64_t first, int count) {
        auto& made = boxes_.emplace_back();
        for (auto i = first; i < first + count; ++i)
            made.push_back({2 * i, 0, 2 * i + 1, 1});
        return made;
    }

    void surface(std::string_view id, map::ground_frame frame, std::uint8_t role = 0) {
        surfaces_.push_back({{id, frame, role, 0}, {}, {}});
    }
    map::effective_surface& find_surface(std::string_view id) {
        return *std::ranges::find(surfaces_, id, [](const auto& row) { return row.ground.id; });
    }
    void tiles(map::ground_frame frame, bool raised, bool legacy) {
        surface("tiles", frame);
        auto& row = surfaces_.back();
        row.ground.policy = legacy ? 1 : 0;
        if (raised)
            row.indoor = map::space_indoor_span{"span", ref("cave"), 3, 9, {}};
        surface("wide", wide);
        footprint("wide", {"wide", 0, 0},
                  {legacy ? map::bound_kind::legacy_exterior_v1 : map::bound_kind::support_floor, "tiles", {}},
                  open_top);
    }
    void footprint(std::string_view id, map::patch_key_view lattice, map::bound_ref lower, map::bound_ref upper,
                   int count = 1) {
        home_.records.push_back({id, map::space_footprint{ref("cave"), lattice, slots(0, count), lower, upper}});
    }
    void chain(std::string_view id, int segments) {
        auto& knots = knots_.emplace_back();
        for (int i = 0; i <= segments; ++i)
            knots.push_back({vertex(i), 100});
        home_.records.push_back({id, map::boundary_chain{map::chain_kind::authored, {}, knots}});
    }
    void portal(std::string_view id, std::string_view band, int segments) {
        auto& line = lines_.emplace_back();
        for (int i = 0; i <= segments; ++i)
            line.push_back(vertex(i));
        home_.records.push_back({id, map::cave_portal{ref("cave"), ref("cave"), line, ref(band), {}}});
    }
    void door_window(int count) {
        view_.scope.limits = {};
        view_.scope.minimum = {0.F, -8.F};
        view_.scope.maximum = {16.F, 0.F};
        home_.width = 16;
        home_.depth = 8;
        auto& occupied = slots_.emplace_back();
        for (int i = 0; i < 128; ++i)
            occupied.push_back(i / 16 * 64 + i % 16);
        home_.records.push_back(
            {"room-floor", map::space_footprint{ref("cave"), home, occupied, floor_bound, open_top}});
        storeys_.push_back({"low", {}, 1});
        storeys_.push_back({"high", {}, 1});
        for (int i = 0; i < 256; ++i) {
            const auto id = name("room", i);
            const auto bottom = name("bottom", i), top = name("top", i);
            const int x = i % 16, z = i % 128 / 16, low = i < 128 ? 1 : 3;
            const map::lattice_vertex start{"floor", {x, z, 1}}, end{"floor", {x + 1, z, 1}};
            auto& rects = boxes_.emplace_back();
            rects.push_back({x, z, x + 1, z + 1});
            home_.records.push_back({id, space(map::space_kind::room, ref("cave"))});
            home_.records.push_back({name("prism", i), map::prism_domain{ref(id),
                                                                         ref("cave"),
                                                                         "",
                                                                         i < 128 ? "low" : "high",
                                                                         {unit.lattice, rects, {}},
                                                                         static_cast<float>(low),
                                                                         static_cast<float>(low + 1)}});
            const auto add_band = [&](std::string_view band, int height) {
                auto& knots = knots_.emplace_back();
                knots.push_back({start, height});
                knots.push_back({end, height});
                home_.records.push_back({band, map::boundary_chain{map::chain_kind::authored, {}, knots}});
            };
            add_band(bottom, low * 100);
            add_band(top, (low + 1) * 100);
            auto& line = lines_.emplace_back();
            line.push_back(start);
            line.push_back(end);
            home_.records.push_back(
                {name("door", i), map::cave_portal{ref("cave"), ref(id), line, ref(bottom), ref(top)}});
        }
        while (home_.records.size() < static_cast<std::size_t>(count))
            home_.records.push_back({name("unoccupied", static_cast<int>(home_.records.size())),
                                     space(map::space_kind::cave, ref("cave"))});
    }
    void room(std::string_view id, std::span<const map::water_rect> rects, std::span<const map::water_ring> rings) {
        if (storeys_.empty())
            storeys_.push_back({"storey", {}, 1});
        home_.records.push_back({id, space(map::space_kind::room, ref("cave"))});
        home_.records.push_back(
            {names_.emplace_back("prism-" + std::string(id)),
             map::prism_domain{ref(id), ref("cave"), "", "storey", {unit.lattice, rects, rings}, 1, 2}});
    }

    void finish() {
        patches_.push_back(std::move(home_));
        std::ranges::sort(patches_, [](const auto& a, const auto& b) { return map::key_compare(a.key, b.key) < 0; });
        finished_.reserve(patches_.size());
        for (auto& row : patches_) {
            const auto cells = static_cast<std::size_t>(row.width) * static_cast<std::size_t>(row.depth);
            const auto corners = static_cast<std::size_t>(row.width + 1) * static_cast<std::size_t>(row.depth + 1);
            auto storage =
                std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 20U);
            auto* heights = storage->allocate<std::int32_t>(corners);
            auto* rows = storage->allocate<map::surface_cell>(cells);
            auto* presence = storage->allocate<std::uint64_t>((cells + 63) / 64);
            auto* edges = storage->allocate<map::edge_subdivision>(4);
            std::fill_n(heights, corners, 0);
            std::fill_n(rows, cells, row.cell);
            std::fill_n(presence, (cells + 63) / 64,
                        !row.present      ? std::uint64_t{0}
                        : cells % 64 != 0 ? (std::uint64_t{1} << cells) - 1
                                          : ~std::uint64_t{0});
            for (std::uint8_t edge = 0; edge < 4; ++edge)
                edges[edge] = {0, 0, edge, row.edge_segments};
            storage->view = {row.key,
                             {0, 0, row.width, row.depth},
                             {heights, corners},
                             {rows, cells},
                             {presence, (cells + 63) / 64},
                             {},
                             {edges, row.edge_segments == 0 ? std::size_t{0} : std::size_t{4}},
                             {}};
            storage->records.assign(row.records.begin(), row.records.end());
            finished_.push_back(map::patch_storage::finish(std::move(storage)));
            reads_.push_back({row.key, map::surface_patch_status::present, &finished_.back(), {}});
            for (const auto& record : row.records)
                records_.push_back({{record.id, row.key}, {}});
        }
        std::ranges::sort(records_, [](const auto& a, const auto& b) {
            return map::compare_record_ref(a.reference, b.reference) < 0;
        });
        if (posed_prism_)
            std::ranges::find(records_, "prism-room", [](const auto& row) { return row.reference.id; })->pose = placed;
        std::ranges::sort(surfaces_, {}, [](const auto& row) { return row.ground.id; });
        view_.surfaces = surfaces_;
        view_.reads = reads_;
        view_.records = records_;
        view_.building.storeys = storeys_;
    }

    map::map_effective_view view_{};
    patch home_{home, 1, 1};
    std::vector<patch> patches_;
    std::vector<map::effective_surface> surfaces_;
    std::vector<map::surface_patch> finished_;
    std::vector<map::space_patch_read> reads_;
    std::vector<map::space_record_read> records_;
    std::vector<map::space_storey> storeys_;
    std::vector<map::prefab_reference> roofs_;
    std::vector<map::prefab_roof_group> groups_;
    std::vector<map::prefab_roof_link> links_;
    std::deque<std::string> names_;
    std::deque<std::vector<std::int32_t>> slots_;
    std::deque<std::vector<map::water_rect>> boxes_;
    std::deque<std::vector<map::lattice_address>> corners_;
    std::vector<map::water_ring> rings_;
    std::deque<std::vector<map::chain_vertex>> knots_;
    std::deque<std::vector<map::lattice_vertex>> lines_;
    bool posed_prism_ = false;
};

/// The header of a growing scene and the smallest allowance that prepares it on each side.
struct room_growth_row {
    std::string thing;
    int count;
    std::uint64_t header, native, managed;
};

inline std::vector<room_growth_row> room_growth_rows() {
    std::ifstream file("fixtures/map/room-byte-growth.tsv", std::ios::binary);
    std::string line;
    std::getline(file, line);
    std::vector<room_growth_row> rows;
    for (room_growth_row row; file >> row.thing >> row.count >> row.header >> row.native >> row.managed;)
        rows.push_back(row);
    if (rows.empty() || rows.size() % 2 != 0)
        throw std::runtime_error("room-byte-growth.tsv needs two sizes of each thing");
    return rows;
}

} // namespace map_space_tests
