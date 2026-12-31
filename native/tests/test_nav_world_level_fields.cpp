#include "environment.hpp"
#include "nav_level_world.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <iostream>
#include <string>
#include <vector>

namespace {

namespace nav = nav_test::nav;
using nav_test::gap;
using nav_test::level_map;

/// What a strip of columns has of a floor: a stand, only the captured surface, or nothing.
enum class kept : uint8_t { stand, surface, nothing };

/// A place in cells, whole numbers in the middle of each.
struct cell_point {
    double x, z;
};

/// Two floors, one over the other, that slope alike or apart, with a strip in which one of them or both carry no stand.
/// All heights are whole numbers of a unit that a float holds exactly.
struct floor_field {
    int along_x, along_z; ///< The slope of the lower floor for each cell.
    int between, apart;   ///< From the lower floor to the upper one, in the middle and more for each cell along Z.
    kept lower, upper;
    int strip; ///< How many columns wide.

    static constexpr int width = 5, depth = 8, leg_row = 1, strip_row = 3;

    [[nodiscard]] double height(int level, cell_point at) const noexcept {
        const double low = along_x * at.x + along_z * at.z;
        return level == 0 ? low : low + between + apart * (at.z - strip_row);
    }
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The level comes first, as in every map.
    [[nodiscard]] kept at(int level, int z) const noexcept {
        if (z < strip_row || z >= strip_row + strip)
            return kept::stand;
        return level == 0 ? lower : upper;
    }
};

constexpr float unit = 3.0F / 64.0F;
constexpr int step_units = 8;

constexpr kept next(kept now) noexcept { return static_cast<kept>(static_cast<int>(now) + 1); }

struct field_counts {
    std::size_t asked{}, wrong_yes{}, wrong_no{}, doubtful{}, behind{};
    std::size_t sloping{}, sloping_yes{},
        sloping_no{};         ///< Feet on the slope itself, where a wall keeps the rest level.
    int gentlest{step_units}; ///< The slope along Z of these fields with a wrong yes.
};

/// Many fields beside each other in one map.
class field_sheet {
  public:
    static constexpr int per_row = 18, rows = 14;
    static constexpr std::size_t most = std::size_t{per_row} * rows;

    field_sheet(std::span<const floor_field> fields, int room_units)
        : fields_(fields), map_(sheet(fields, room_units)), world_(map_, {-7, 3}) {}

    /// Rests a body on every floor of every column of each field and asks for the legs of both floors, both ways.
    void ask(field_counts& counts) {
        std::vector<khaoz_nav_leg_body> bodies;
        std::vector<expected> right;
        for (std::size_t i = 0; i < fields_.size(); ++i)
            for (const int level : {0, 1})
                add(i, level, bodies, right);
        rest(bodies, right);
        std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
        REQUIRE(khaoz_nav_world_check_levels(world_.token(), bodies.data(), static_cast<uint32_t>(bodies.size()),
                                             verdicts.data()) == KHAOZ_OK);
        counts.asked += bodies.size();
        for (std::size_t i = 0; i < bodies.size(); ++i) {
            const auto& at = right[i];
            const bool said = verdicts[i].verdict == nav_test::yes;
            const bool sloping = !at.open && !at.rests;
            counts.sloping += static_cast<std::size_t>(sloping);
            if (said == at.on)
                continue;
            if (sloping) {
                ++(said ? counts.sloping_yes : counts.sloping_no);
                if (const auto& field = fields_[at.field]; said)
                    counts.gentlest = std::min(
                        counts.gentlest, std::max(std::abs(field.along_z), std::abs(field.along_z + field.apart)));
            } else if (said)
                report(counts.wrong_yes++, "yes", at, bodies[i]);
            else if (at.behind)
                ++counts.behind;
            else if (at.open)
                ++counts.doubtful;
            else
                report(counts.wrong_no++, "no", at, bodies[i]);
        }
    }

  private:
    struct expected {
        std::size_t field;
        int leg, floor, x, z;
        bool on;     ///< Whether the floor is that of the leg.
        bool open;   ///< It carries no stand there.
        bool behind; ///< The level of the leg has no stand in a column before it.
        bool rests;  ///< The feet are at the height of the rest question.
    };

    static nav::direction corner(std::size_t field) {
        const int i = static_cast<int>(field);
        return {(i % per_row) * (floor_field::width + 1), (i / per_row) * (floor_field::depth + 1)};
    }

    static level_map sheet(std::span<const floor_field> fields, int room_units) {
        level_map map(per_row * (floor_field::width + 1), rows * (floor_field::depth + 1), 2);
        map.step = step_units * unit;
        map.body_height = room_units * static_cast<double>(unit);
        map.radius = 0.1;
        for (std::size_t i = 0; i < fields.size(); ++i) {
            const auto first = corner(i);
            for (int z = 0; z < floor_field::depth; ++z)
                for (int x = 0; x < floor_field::width; ++x)
                    for (const int level : {0, 1}) {
                        const auto height = static_cast<float>(fields[i].height(
                                                level, {static_cast<double>(x), static_cast<double>(z)})) *
                                            unit;
                        const auto has = fields[i].at(level, z);
                        if (has == kept::stand)
                            map.at({static_cast<std::size_t>(level), first.x + x, first.z + z}) = height;
                        else if (has == kept::surface)
                            map.closed[{first.x + x, first.z + z}].push_back({height, 9.0F, 0});
                    }
        }
        return map;
    }

    void add(std::size_t field, int leg_level, std::vector<khaoz_nav_leg_body>& bodies, std::vector<expected>& right) {
        const auto& at = fields_[field];
        const auto first = corner(field);
        const auto on_leg = [&](int x) { return nav::node{leg_level, first.x + x, first.z + floor_field::leg_row}; };
        for (const bool back : {false, true})
            for (int z = 0; z < floor_field::depth; ++z)
                for (const int level : {0, 1}) {
                    const auto has = at.at(level, z);
                    if (has == kept::nothing)
                        continue;
                    bool behind = false;
                    for (int before = floor_field::leg_row; before < z; ++before)
                        behind |= at.at(leg_level, before) != kept::stand;
                    for (const auto& [off_x, off_z] : {std::pair{0.0, 0.0},
                                                       {0.46, 0.46},
                                                       {-0.46, 0.46},
                                                       {0.46, -0.46},
                                                       {-0.46, -0.46},
                                                       {0.0, 0.46}}) {
                        constexpr int x = 2;
                        const auto height = static_cast<float>(at.height(level, {x + off_x, z + off_z}) * unit);
                        const auto feet = world_.at(static_cast<float>((first.x + x + 0.5 + off_x) * 0.25), height,
                                                    static_cast<float>((first.z + z + 0.5 + off_z) * 0.25));
                        const nav_test::map_leg leg{on_leg(back ? 4 : 0), on_leg(back ? 0 : 4)};
                        const expected row{
                            field,  leg_level, level, first.x + x, first.z + z, level == leg_level, has != kept::stand,
                            behind, false};
                        bodies.push_back(world_.body(leg, feet));
                        right.push_back(row);
                        if (has == kept::stand) {
                            bodies.push_back(bodies.back());
                            right.push_back(row);
                            right.back().rests = true;
                        }
                    }
                }
    }

    void rest(std::span<khaoz_nav_leg_body> bodies, std::span<const expected> right) {
        std::vector<khaoz_nav_rest_point> points;
        for (std::size_t i = 0; i < bodies.size(); ++i)
            if (right[i].rests)
                points.push_back(
                    {bodies[i].feet.x, bodies[i].feet.z, world_.stand({right[i].floor, right[i].x, right[i].z})});
        std::vector<khaoz_nav_rest> rests(points.size());
        REQUIRE(khaoz_nav_rest_heights(world_.token(), points.data(), static_cast<uint32_t>(points.size()),
                                       rests.data()) == KHAOZ_OK);
        REQUIRE(std::ranges::all_of(rests, [](const auto& rest) { return rest.state == KHAOZ_NAV_REST_FOUND; }));
        for (std::size_t i = 0, next = 0; i < bodies.size(); ++i)
            if (right[i].rests)
                bodies[i].feet.y = rests[next++].height;
    }

    void report(std::size_t before, const char* said, const expected& at, const khaoz_nav_leg_body& body) const {
        if (before >= 6)
            return;
        const auto& field = fields_[at.field];
        MESSAGE("wrong ", said, ": slope ", field.along_x, ", ", field.along_z, " between ", field.between, " apart ",
                field.apart, " lower ", static_cast<int>(field.lower), " upper ", static_cast<int>(field.upper),
                " strip ", field.strip, " leg on ", at.leg, " body on ", at.floor, " cell ",
                body.feet.x * 4.0F - static_cast<float>(corner(at.field).x) + 7.0F, ", ",
                body.feet.z * 4.0F - static_cast<float>(corner(at.field).z) - 3.0F, " height ", body.feet.y / unit);
    }

    std::span<const floor_field> fields_;
    level_map map_;
    nav_test::level_world world_;
};

/// Fields whose floors leave the body its room everywhere, all of them or a choice.
std::vector<floor_field> fields_for(int room_units, bool tilted, bool all) {
    std::vector<floor_field> fields;
    const auto add = [&](floor_field field) {
        const int rows_after = floor_field::depth - floor_field::strip_row;
        if (field.between - std::abs(field.apart) * rows_after < room_units ||
            std::abs(field.along_z + field.apart) > step_units)
            return;
        for (field.lower = kept::stand; field.lower <= kept::nothing; field.lower = next(field.lower))
            for (field.upper = kept::stand; field.upper <= kept::nothing; field.upper = next(field.upper))
                if (field.lower != kept::stand || field.upper != kept::stand)
                    fields.push_back(field);
    };
    const std::vector<int> tilts = tilted ? std::vector{-4, -2, 2, 4} : std::vector{0};
    for (int along_x = -step_units; along_x <= step_units; along_x += all ? 1 : step_units)
        for (int along_z = -step_units; along_z <= step_units; along_z += all ? 1 : 4)
            for (int between = room_units; between <= std::max(room_units + 2, 3 * step_units); between += all ? 1 : 3)
                for (const int apart : tilts)
                    for (const int strip : {1, 2})
                        add({along_x, along_z, between, apart, {}, {}, strip});
    return fields;
}

} // namespace

TEST_SUITE("nav_world_levels") {

    TEST_CASE("over two floors with columns that carry no stand no body is on the other floor") {
        // With the room of a body in units this goes through all of its fields.
        const auto chosen = khaoz::test::env_value("KHAOZ_NAV_LEVEL_FIELDS");
        const bool all = !chosen.empty();
        for (const int room : all ? std::vector{std::stoi(chosen)} : std::vector{8, 10, 16, 36}) {
            CAPTURE(room);
            for (const bool tilted : {false, true}) {
                CAPTURE(tilted);
                const auto fields = fields_for(room, tilted, all);
                field_counts counts;
                for (std::size_t first = 0; first < fields.size(); first += field_sheet::most) {
                    const auto some =
                        std::span(fields).subspan(first, std::min(field_sheet::most, fields.size() - first));
                    field_sheet(some, room).ask(counts);
                }
                CHECK(counts.wrong_yes == 0);
                CHECK(counts.wrong_no == 0);
                if (all)
                    std::cout << "FIELDS room " << room << " tilted " << tilted << " fields " << fields.size()
                              << " asked " << counts.asked << " wrong yes " << counts.wrong_yes << " wrong no "
                              << counts.wrong_no << " in doubt " << counts.doubtful << " behind " << counts.behind
                              << " on the slope beside a wall " << counts.sloping << " yes " << counts.sloping_yes
                              << " from a slope of " << counts.gentlest << " no " << counts.sloping_no << '\n';
            }
        }
    }
}
