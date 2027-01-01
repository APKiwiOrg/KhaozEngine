#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"
#include "map_random_rows.hpp"

#include "worlddata/map/folder_areas.hpp"
#include "worlddata/map/folder_pages.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_row_form.hpp"
#include "worlddata/map/surface_incidence.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <numbers>
#include <numeric>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// A hair is the 65,536th part of a metre, and the points of a line are given in hairs.
constexpr std::int64_t hairs = 65'536;
/// 655 hairs are just less than a centimetre, and 656 are more.
constexpr std::int64_t centimetre = hairs / 100;

using span_of_squares = std::array<std::int32_t, 4>;
struct point {
    std::int64_t x;
    std::int64_t z;
};
struct line {
    point from;
    point to;
};

/// The area of a record with this line, whose numbers count parts of a metre.
reach_area area(const line& points, const std::optional<effective_transform>& pose = std::nullopt,
                std::int32_t parts = hairs) {
    const lattice_points all{{{1, parts}, {1, 100}, row_direction::positive_z},
                             {{points.from.x, points.from.z, 1}, {points.to.x, points.to.z, 1}},
                             pose};
    return with_borders(area_of(std::span(&all, 1)));
}
span_of_squares squares_of(const reach_area& area) { return {area.first.x, area.first.z, area.last.x, area.last.z}; }

} // namespace

REGISTER_EXCEPTION_TRANSLATOR(const folder_refused& refused) {
    return doctest::String(describe(refused.detail).c_str());
}

TEST_SUITE_BEGIN("map_folder_record_borders");

TEST_CASE("a record counts in every square that it touches, and a lake only up to its border") {
    struct end {
        std::int64_t beside;
        bool listed;
    };
    constexpr std::array ends{end{-centimetre - 1, false}, end{-centimetre, true}, end{-1, true}, end{0, true},
                              end{1, true}};
    constexpr std::array borders{-32'767, -8, -1, 0, 1, 8, 32'767};
    constexpr auto far = 10 * hairs, middle = 11 * hairs;
    for (const auto border : borders)
        for (const auto& [beside, listed] : ends) {
            CAPTURE(border);
            CAPTURE(beside);
            const auto west = border - 1;
            // It ends beside the border, on x, on z and in the corner.
            const auto at = 64 * hairs * border + beside;
            const auto last = listed ? border : west;
            CHECK(squares_of(area({{at - far, far}, {at, middle}})) == span_of_squares{west, 0, last, 0});
            CHECK(squares_of(area({{far, at - far}, {middle, at}})) == span_of_squares{0, west, 0, last});
            CHECK(squares_of(area({{at - far, at - far}, {at, at}})) == span_of_squares{west, west, last, last});
            // It begins there.
            const auto from = 64 * hairs * border - beside;
            const auto first = listed ? west : border;
            CHECK(squares_of(area({{from, far}, {from + far, middle}})) == span_of_squares{first, 0, border, 0});
            CHECK(squares_of(area({{far, from}, {middle, from + far}})) == span_of_squares{0, first, 0, border});
            CHECK(squares_of(area({{from, from}, {from + far, from + far}})) ==
                  span_of_squares{first, first, border, border});
        }
    // Squares have an end, and nothing stands beyond it.
    CHECK(squares_of(area({{-2'097'152, 1}, {-2'097'150, 1}}, {}, 1)) == span_of_squares{-32'768, 0, -32'768, 0});
    CHECK(squares_of(area({{2'097'150, 1}, {2'097'152, 1}}, {}, 1)) == span_of_squares{32'767, 0, 32'767, 0});
    const lattice_points lake{{{1, 1}, {1, 100}, row_direction::positive_z}, {{0, 0, 1}, {64, 64, 1}}, std::nullopt};
    CHECK(squares_of(area_of(std::span(&lake, 1))) == span_of_squares{0, 0, 0, 0});
    CHECK(squares_of(with_borders(area_of(std::span(&lake, 1)))) == span_of_squares{-1, -1, 1, 1});
}

TEST_CASE("a moved or a turned record touches what its widened box touches") {
    const effective_transform moved{100, 0, -30, 0, 1};
    const effective_transform turned{100, 0, -30, std::numbers::pi / 2, 1};
    struct end {
        std::int64_t beside;
        std::int32_t last;
    };
    constexpr auto far = 10 * hairs;
    // The widened box is a 2^20th of a metre larger, and that is less than the hair that stays out here.
    for (const auto& [beside, last] :
         {end{-centimetre - 1, 0}, end{-centimetre, 1}, end{-1, 1}, end{0, 1}, end{1, 1}}) {
        CAPTURE(beside);
        const auto at = 64 * hairs + beside;
        for (const bool turns : {false, true}) {
            CAPTURE(turns);
            // Where a point of the world lies on the floor. A quarter turn takes z to x, and x to -z.
            const auto on_floor = [&](const point& world) {
                const point from{world.x - 100 * hairs, world.z + 30 * hairs};
                return turns ? point{-from.z, from.x} : from;
            };
            const auto reached = [&](const line& world) {
                return squares_of(area({on_floor(world.from), on_floor(world.to)}, turns ? turned : moved));
            };
            CHECK(reached({{at - far, far}, {at, far}}) == span_of_squares{0, 0, last, 0});
            CHECK(reached({{far, at - far}, {far, at}}) == span_of_squares{0, 0, 0, last});
            CHECK(reached({{at - far, at - far}, {at, at}}) == span_of_squares{0, 0, last, last});
        }
    }
}

TEST_CASE("no side of a box is rounded inward") {
    struct side {
        std::int64_t at;
        std::int64_t below;
        std::int64_t above;
    };
    // The nearest centimetre would take 1.006 m to 101 and 1.004 m to 100, and the way to zero takes -1.004 m to -100.
    for (const auto& [at, below, above] :
         {side{1'006, 100, 101}, side{1'004, 100, 101}, side{-1'004, -101, -100}, side{-1'006, -101, -100}})
        for (const auto& pose :
             {std::optional<effective_transform>{}, std::optional(effective_transform{0, 0, 0, 0, 1})}) {
            CAPTURE(at);
            CAPTURE(pose.has_value());
            CHECK(area({{at, at}, {at, at}}, pose, 1'000).box ==
                  std::array<std::int64_t, 4>{below, below, above, above});
        }
}

namespace {

struct cell_range {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;

    void add(const cell_range& other) {
        *this = {std::min(min_x, other.min_x), std::min(min_z, other.min_z), std::max(max_x, other.max_x),
                 std::max(max_z, other.max_z)};
    }
    auto operator<=>(const cell_range&) const = default;
};

std::int64_t below(std::int64_t value, std::int64_t parts) { return value / parts - (value % parts < 0 ? 1 : 0); }

/// A point of the world: a fraction of a metre on both axes.
struct world_point {
    std::int64_t x;
    std::int64_t z;
    std::int32_t parts;

    [[nodiscard]] cell_range centimetres() const {
        return {below(100 * x, parts), below(100 * z, parts), -below(-100 * x, parts), -below(-100 * z, parts)};
    }
};

using reach_row = std::tuple<std::string, std::int32_t, std::int32_t, cell_range>;

/// Nine small patches around one square, with records that end, begin and turn on its borders and in its corners.
class border_records {
  public:
    border_records(std::uint64_t seed, square_place middle) : random_(seed), middle_(middle), down_(seed % 2 == 0) {
        for (std::int32_t z = -1; z <= 1; ++z)
            for (std::int32_t x = -1; x <= 1; ++x)
                add_patch({middle.x + x, middle.z + z});
    }

    [[nodiscard]] std::set<reach_row> rows(const std::shared_ptr<const verified_assets>& models) const {
        std::set<reach_row> found;
        auto text = read_bytes("fixtures/map/format-10/river/map.json");
        if (!down_)
            text = changed(std::move(text), {"NegativeZ", "PositiveZ"});
        constexpr std::string_view map_id = R"("river")";
        folder_budget budget;
        const auto settings_bytes = folder_bytes_of(text);
        const folder_settings settings(settings_bytes, map_id, budget);
        std::vector<square_pieces> squares(patches_.size());
        for (std::size_t at = 0; at < patches_.size(); ++at) {
            const auto& [square, patch] = patches_[at];
            std::string file(R"({"formatVersion":10,"map":"river","piece":"ground","x":)");
            file.append(std::to_string(square.x)).append(",\"z\":").append(std::to_string(square.z));
            file.append("}\n\n{\"patch\":").append(patch).append("}\n\n{\"end\":true}\n");
            squares[at].place = square;
            squares[at].ground = read_ground_piece(folder_bytes_of(file), square, map_id, budget);
        }
        const auto written = write_pages(
            {settings, {khaoz::worlddata::sha256(settings_bytes.bytes), settings_bytes.bytes.size()}, squares, {}},
            models, budget);
        if (const auto* failure = std::get_if<folder_failure>(&written))
            FAIL(describe(*failure));
        for (const auto& file : std::get<written_files>(written)) {
            if (file.name.kind != folder_kind::reach)
                continue;
            const auto page = read_reach_page(folder_bytes_of(file.text), file.name.place, map_id, budget);
            for (const auto& row : page.things)
                if (row.kind == thing_kind::record)
                    CHECK(found
                              .emplace(canonical_decoded(row.id), row.square.x, row.square.z,
                                       cell_range{row.box[0], row.box[1], row.box[2], row.box[3]})
                              .second);
        }
        return found;
    }

    /// Every square beside its own one that the box of a record touches.
    [[nodiscard]] std::set<reach_row> wanted() const {
        std::set<reach_row> result;
        for (const auto& [id, record] : records_)
            for (std::int32_t z = middle_.z - 4; z <= middle_.z + 4; ++z)
                for (std::int32_t x = middle_.x - 4; x <= middle_.x + 4; ++x) {
                    const auto& box = record.box;
                    const auto touches = [](std::int32_t square, std::int64_t low, std::int64_t high) {
                        return high >= std::int64_t{6'400} * square && low <= std::int64_t{6'400} * (square + 1);
                    };
                    if (square_place{x, z} != record.home && touches(x, box.min_x, box.max_x) &&
                        touches(z, box.min_z, box.max_z))
                        result.emplace(id, x, z, box);
                }
        return result;
    }

    /// What format 9 finds at a patch and what has no row in the square of this patch.
    [[nodiscard]] std::vector<std::string> lost(const std::set<reach_row>& rows) {
        std::vector<surface_patch> patches;
        patches.reserve(patches_.size());
        for (const auto& [square, text] : patches_)
            patches.push_back(row_form::read_patch(text));
        ground_surface floor;
        floor.id = "floor";
        floor.frame.lattice = {{1, 1}, {1, 100}, down_ ? row_direction::negative_z : row_direction::positive_z};
        const resident_records records(patches, {floor});
        const auto incidents = incident_rows(records);
        std::vector<std::string> result;
        for (std::size_t at = 0; at < incidents.size(); ++at) {
            const auto& key = records.patches()[at]->data().key;
            const auto x = static_cast<std::int32_t>(key.slot_x);
            const auto z = static_cast<std::int32_t>(down_ ? -key.slot_z - 1 : key.slot_z);
            for (const auto row : incidents[at]) {
                const std::string id(records.rows()[row].record->id);
                ++found_in_format_9;
                const auto next = rows.lower_bound({id, x, z, cell_range{INT64_MIN, 0, 0, 0}});
                if (next == rows.end() || std::get<0>(*next) != id || std::get<1>(*next) != x ||
                    std::get<2>(*next) != z)
                    result.push_back(id + " at " + std::to_string(x) + "," + std::to_string(z));
            }
        }
        return result;
    }

    std::size_t found_in_format_9 = 0;
    std::size_t ends_on_border = 0;
    std::size_t begins_on_border = 0;
    std::size_t turns_on_border = 0;
    std::size_t in_corner = 0;

  private:
    struct made_record {
        square_place home;
        cell_range box;
    };
    struct made_chain {
        std::string reference;
        cell_range box;
    };

    std::int64_t slot_z(std::int32_t square) const { return down_ ? -std::int64_t{square} - 1 : square; }
    std::string key_of(square_place square) const {
        return R"({"surfaceId":"floor","slotX":")" + std::to_string(square.x) + R"(","slotZ":")" +
               std::to_string(slot_z(square.z)) + "\"}";
    }
    std::string reference_to(std::string_view id, square_place home) const {
        return R"({"id":")" + std::string(id) + R"(","anchor":)" + key_of(home) + "}";
    }
    std::string vertex(const world_point& at) const {
        return R"({"surfaceId":"floor","address":{"x":")" + std::to_string(at.x) + R"(","z":")" +
               std::to_string(down_ ? -at.z : at.z) + R"(","d":)" + std::to_string(at.parts) + "}}";
    }

    /// A point on a border of the middle square, a part of a metre beside it, or somewhere else.
    world_point next_point() {
        constexpr std::array parts_of{1, 1, 1, 3, 50, 64};
        const auto parts = parts_of[random_.below(parts_of.size())];
        const auto along = [&](std::int32_t square) {
            const auto border = 64 * (std::int64_t{square} + static_cast<std::int64_t>(random_.below(2))) * parts;
            constexpr std::array<std::int64_t, 6> steps{-32, -4, 4, 20, 32, 64};
            switch (random_.below(4)) {
            case 0:
            case 1:
                return border;
            case 2:
                return border + (random_.below(2) == 0 ? -1 : 1);
            default:
                return border + steps[random_.below(steps.size())] * parts;
            }
        };
        const auto x = along(middle_.x), z = along(middle_.z);
        const auto shared = std::gcd(std::gcd(x, z), std::int64_t{parts});
        return {x / shared, z / shared, static_cast<std::int32_t>(parts / shared)};
    }

    void count(const std::vector<world_point>& line, const cell_range& box) {
        const auto on_border = [](const world_point& at, std::int64_t value) {
            return value % (std::int64_t{64} * at.parts) == 0;
        };
        ends_on_border += box.max_x % 6'400 == 0 || box.max_z % 6'400 == 0 ? 1U : 0U;
        begins_on_border += box.min_x % 6'400 == 0 || box.min_z % 6'400 == 0 ? 1U : 0U;
        for (std::size_t at = 0; at < line.size(); ++at) {
            const bool x = on_border(line[at], line[at].x), z = on_border(line[at], line[at].z);
            in_corner += x && z ? 1U : 0U;
            turns_on_border += at != 0 && at + 1 != line.size() && (x || z) ? 1U : 0U;
        }
    }

    std::string chain(const std::string& id, square_place home) {
        std::vector<world_point> line;
        const auto length = 2 + random_.below(3);
        while (line.size() < length)
            if (const auto next = next_point(); line.empty() || next.centimetres() != line.back().centimetres())
                line.push_back(next);
        auto box = line.front().centimetres();
        std::string vertices;
        for (const auto& at : line) {
            box.add(at.centimetres());
            vertices.append(vertices.empty() ? "" : ",")
                .append(R"({"vertex":)")
                .append(vertex(at))
                .append(R"(,"heightUnits":null})");
        }
        count(line, box);
        records_[id] = {home, box};
        chains_.push_back({reference_to(id, home), box});
        return R"({"type":"chain","id":")" + id + R"(","kind":0,"sourcePatch":)" + key_of(home) + R"(,"vertices":[)" +
               vertices + "]}";
    }
    std::string strip(const std::string& id, square_place home) {
        const auto& lower = chains_[random_.below(chains_.size())];
        const auto& upper = chains_[random_.below(chains_.size())];
        auto box = lower.box;
        box.add(upper.box);
        records_[id] = {home, box};
        return R"({"type":"strip","id":")" + id + R"(","lowerChain":)" + lower.reference + R"(,"upperChain":)" +
               upper.reference + R"(,"facing":0,"materialId":1})";
    }
    /// One cell in a corner of the slot, or all four of them.
    std::string opening(const std::string& id, square_place home) {
        constexpr std::array<std::int64_t, 2> sides{0, 63};
        const auto x = sides[random_.below(2)], z = sides[random_.below(2)];
        const bool all = random_.below(4) == 0;
        const auto low_z = down_ ? 63 - z : z;
        const auto at_x = std::int64_t{6'400} * home.x, at_z = std::int64_t{6'400} * home.z;
        records_[id] = {
            home, all ? cell_range{at_x, at_z, at_x + 6'400, at_z + 6'400}
                      : cell_range{at_x + 100 * x, at_z + 100 * low_z, at_x + 100 * (x + 1), at_z + 100 * (low_z + 1)}};
        openings_.push_back({reference_to(id, home), records_[id].box});
        return R"({"type":"opening","id":")" + id + R"(","patch":)" + key_of(home) + R"(,"slotCells":[)" +
               (all ? "0,63,4032,4095" : std::to_string(z * 64 + x)) + "]}";
    }
    std::string link(const std::string& id, square_place home) {
        const auto& first = openings_[random_.below(openings_.size())];
        const auto& wall = chains_[random_.below(chains_.size())];
        auto box = first.box;
        box.add(wall.box);
        records_[id] = {home, box};
        const auto room = reference_to("outside", middle_);
        return R"({"type":"link","id":")" + id + R"(","upperSpace":)" + room + R"(,"lowerSpace":)" + room +
               R"(,"openings":[)" + first.reference + R"(],"portals":[],"geometryOwners":[)" + wall.reference + "]}";
    }

    void add_patch(square_place square) {
        constexpr std::string_view row =
            R"("width":4,"depth":4,"heights":"g////7X///8ZAAAAZAAAAGQAAACD////tf///xkAAABkAAAAZAAAAIP///+1////GQAAAGQAAABkAAAAg////7X///8ZAAAAZAAAAGQAAACD////tf///xkAAABkAAAAZAAAAA==","cells":"AQAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAQAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAQAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAQAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAQAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAQAAAAAAAAA=","presence":"//8AAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[)";
        std::string records;
        const auto add = [&](const std::string& record) { records.append(records.empty() ? "" : ",").append(record); };
        const auto name = [&](int number) {
            return "r" + std::to_string(number) + "-" + std::to_string(square.x - middle_.x + 1) +
                   std::to_string(square.z - middle_.z + 1);
        };
        if (square == middle_)
            add(R"({"type":"space","id":"outside","kind":1,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})");
        add(chain(name(1), square));
        add(chain(name(2), square));
        add(strip(name(3), square));
        add(opening(name(4), square));
        add(link(name(5), square));
        // The patch fills one corner of its slot.
        const auto corner = [&] { return random_.below(2) == 0 ? "0" : "60"; };
        const auto x = corner(), z = corner();
        patches_.emplace_back(square, R"({"key":)" + key_of(square) + R"(,"cellMinX":)" + x + R"(,"cellMinZ":)" + z +
                                          "," + std::string(row) + records + "]}");
    }

    map_random::random_bits random_;
    square_place middle_;
    /// Whether the rows of the floor go down with z.
    bool down_;
    std::map<std::string, made_record> records_;
    std::vector<made_chain> chains_;
    std::vector<made_chain> openings_;
    std::vector<std::pair<square_place, std::string>> patches_;
};

} // namespace

TEST_CASE("whatever format 9 finds at a patch stands in its square or has a row there") {
    constexpr std::array middles{square_place{0, 0},  square_place{8, 8},   square_place{7, 0},
                                 square_place{8, -1}, square_place{-8, -9}, square_place{-1, 7}};
    const auto models = models_of("river");
    std::size_t found = 0, ends = 0, begins = 0, turns = 0, corners = 0;
    for (std::uint64_t seed = 1; seed <= 48; ++seed) {
        CAPTURE(seed);
        border_records map(seed, middles[seed % middles.size()]);
        const auto rows = map.rows(models);
        CHECK(rows == map.wanted());
        CHECK(map.lost(rows) == std::vector<std::string>{});
        found += map.found_in_format_9;
        ends += map.ends_on_border;
        begins += map.begins_on_border;
        turns += map.turns_on_border;
        corners += map.in_corner;
    }
    CHECK(found > 3'500);
    CHECK(ends > 200);
    CHECK(begins > 200);
    CHECK(turns > 200);
    CHECK(corners > 200);
}

TEST_CASE("a room that fills its square is in no other one") {
    const map_copy copy("shore");
    const auto models = models_of("shore");
    constexpr std::string_view file = "pieces/s_0_-1.ground.jsonl", id = R"("shore-room-domain")";
    const auto before = copy.read(file);
    CHECK(rows_with(pages_of(copy.path(""), models), folder_kind::reach, id).size() == 1);
    const auto at = before.find(R"("rects":[)", before.find(id));
    REQUIRE(at != std::string::npos);
    auto full = before;
    full.replace(at, full.find(']', at) - at, R"("rects":[{"minX":"0","minZ":"0","maxX":"64","maxZ":"64"})");
    copy.write({file, full});
    CHECK(rows_with(pages_of(copy.path(""), models), folder_kind::reach, id).empty());
}

TEST_CASE("a row whose box does not touch its square is malformed") {
    const map_copy copy("yard");
    constexpr std::string_view file = "pages/r_0_0.reach.jsonl";
    const auto text = copy.read(file);
    const auto read = [&](std::string_view box) {
        folder_budget budget;
        static_cast<void>(
            read_reach_page(folder_bytes_of(changed(text, {"\"tower\",null,0,-1,2060,-1032,3191,44", box})), {0, 0},
                            R"("yard")", budget));
    };
    for (const auto* box : {"\"tower\",null,0,-1,6400,-1032,6500,0", "\"tower\",null,0,-1,-90,6400,0,6500"})
        CHECK_NOTHROW(read(box));
    for (const auto* box : {"\"tower\",null,0,-1,6401,-1032,6500,44", "\"tower\",null,0,-1,2060,-1032,3191,-1",
                            "\"tower\",null,0,-1,-90,0,-1,44", "\"tower\",null,0,-1,2060,6401,3191,6500"}) {
        CAPTURE(box);
        CHECK_THROWS_AS(read(box), folder_refused);
    }
}

TEST_SUITE_END();
