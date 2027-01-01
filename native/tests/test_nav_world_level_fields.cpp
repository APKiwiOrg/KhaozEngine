#include "environment.hpp"
#include "nav_level_world.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <iostream>
#include <optional>
#include <sstream>
#include <string>
#include <vector>

namespace {

namespace nav = nav_test::nav;
using nav_test::gap;
using nav_test::level_map;

/// What a strip of columns has of a floor: a stand, only the captured surface, or nothing.
enum class kept : uint8_t { stand, surface, nothing };

constexpr kept next(kept now) noexcept { return static_cast<kept>(static_cast<int>(now) + 1); }

/// A place in cells, whole numbers in the middle of each.
struct cell_point {
    double x, z;
};

constexpr float unit = 3.0F / 64.0F;
constexpr int step_units = 8;

/// A capsule, as high as it needs room in the middle of a level column.
struct field_body {
    int room; ///< In units.
    double radius;

    [[nodiscard]] double height() const noexcept { return room * static_cast<double>(unit); }
};

/// Two floors, one over the other, that slope alike or apart, with a strip in which one of them or both carry no stand.
/// All heights are whole numbers of a unit that a float holds exactly.
struct floor_field {
    int along_x, along_z; ///< The slope of the lower floor for each cell.
    int between, apart;   ///< From the lower floor to the upper one, in the middle and more for each cell along Z.
    kept lower, upper;
    int strip;   ///< How many columns wide.
    bool narrow; ///< Beside the row of the leg the stands are one column wide, with walls on both sides.

    static constexpr int width = 5, depth = 8, leg_row = 1, strip_row = 3, middle = 2;

    [[nodiscard]] double height(int level, cell_point at) const noexcept {
        const double low = along_x * at.x + along_z * at.z;
        return (level == 0 ? low : low + between + apart * (at.z - strip_row)) * static_cast<double>(unit);
    }
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The level comes first, as in every map.
    [[nodiscard]] kept at(int level, int z) const noexcept {
        if (z < strip_row || z >= strip_row + strip)
            return kept::stand;
        return level == 0 ? lower : upper;
    }
    /// One over the cosine of its slope: so many radiuses the middle of a sphere lies above the floor that it touches.
    [[nodiscard]] double steepness(int level, double cell) const noexcept {
        const double x = along_x * static_cast<double>(unit) / cell;
        const double z = (along_z + (level == 0 ? 0 : apart)) * static_cast<double>(unit) / cell;
        return std::sqrt(1.0 + x * x + z * z);
    }
    /// How far the lowest point of a capsule on the slope lies above the floor straight under it.
    [[nodiscard]] double lift(int level, double cell, double radius) const noexcept {
        return radius * (steepness(level, cell) - 1.0);
    }
    /// Whether a capsule on the lower floor fits under the upper one at a point.
    [[nodiscard]] bool fits(cell_point at, double cell, const field_body& body) const noexcept {
        const double ends = body.radius * (steepness(0, cell) + steepness(1, cell));
        return height(1, at) - height(0, at) >= ends + body.height() - 2.0 * body.radius;
    }
};

struct field_counts {
    std::size_t asked{}, wrong_yes{}, wrong_no{}, wrong_unsure{};
    std::size_t unsure{}; ///< On the level of the leg, and nothing in the column says it.
    std::size_t sloping{},
        sloping_refused{};                 ///< Feet on the slope itself, where a wall keeps the height at rest level.
    std::size_t beside{}, beside_unsure{}; ///< On the level of the leg and nearly at the height at rest.
};

/// Many fields beside each other in one map.
class field_sheet {
  public:
    static constexpr int per_row = 18, rows = 14;
    static constexpr std::size_t most = std::size_t{per_row} * rows;

    field_sheet(std::span<const floor_field> fields, const field_body& body, float cell, nav::direction first)
        : fields_(fields), body_(body), cell_(cell), map_(sheet()), world_(map_, first) {}

    /// Puts a body on every floor of every column of each field, at its height at rest and on the very slope, and asks
    /// for the legs of both floors, both ways.
    void ask(field_counts& counts) const {
        std::vector<khaoz_nav_leg_body> bodies;
        std::vector<expected> right;
        for (const auto& point : points())
            add(point, bodies, right);
        const auto verdicts = check(bodies);
        counts.asked += bodies.size();
        for (std::size_t i = 0; i < bodies.size(); ++i)
            count(verdicts[i].verdict, right[i], bodies[i], counts);
    }

    /// What bodies hear whose feet are far off the height at rest. It may not depend on where the map lies.
    [[nodiscard]] std::vector<uint8_t> far_from_rest() const {
        std::vector<khaoz_nav_leg_body> bodies;
        for (const auto& point : points())
            for (const auto& at_rest : point.rests)
                if (at_rest) {
                    const float height = *at_rest;
                    for (const double off : {-0.5371, -0.4637, -0.1713, 0.3129})
                        for (const int level : {0, 1})
                            bodies.push_back(
                                leg_body(point, {level}, height + static_cast<float>(off * body_.height())));
                }
        std::vector<uint8_t> said;
        for (const auto& verdict : check(bodies))
            said.push_back(verdict.verdict);
        return said;
    }

  private:
    struct asked_point {
        std::size_t field;
        int z;
        cell_point at;
        std::array<std::optional<float>, 2> rests; ///< On the stand of each floor.
    };
    struct body_height {
        int floor;
        float height;
        bool rests;  ///< It is the height at rest on a stand.
        bool beside; ///< It lies as far from that as the feet of a walking body do.
    };
    struct expected {
        std::size_t field;
        int leg, floor;
        bool reached; ///< The level of the leg has a stand in the column and in each one before it.
        bool rests;   ///< The feet are at the height at rest of a stand.
        bool beside;  ///< Or nearly so.
        bool near;    ///< Any stand of the column lies within a step of them.
        bool on_edge; ///< And one of them so nearly a step away that rounding decides.
    };

    [[nodiscard]] std::vector<asked_point> points() const {
        std::vector<asked_point> points;
        for (std::size_t i = 0; i < fields_.size(); ++i)
            for (int z = 0; z < floor_field::depth; ++z)
                for (const auto& [off_x, off_z] :
                     {std::pair{0.0, 0.0}, {0.46, 0.46}, {-0.46, 0.46}, {0.46, -0.46}, {-0.46, -0.46}, {0.0, 0.46}})
                    points.push_back({i, z, {floor_field::middle + off_x, z + off_z}, {}});
        rest(points);
        return points;
    }

    [[nodiscard]] std::vector<khaoz_nav_world_verdict> check(std::span<const khaoz_nav_leg_body> bodies) const {
        std::vector<khaoz_nav_world_verdict> verdicts(bodies.size());
        REQUIRE(khaoz_nav_world_check_levels(world_.token(), bodies.data(), static_cast<uint32_t>(bodies.size()),
                                             verdicts.data()) == KHAOZ_OK);
        return verdicts;
    }

    struct field_leg {
        int level;
        bool back = false;
    };
    [[nodiscard]] khaoz_nav_leg_body leg_body(const asked_point& point, field_leg leg, float height) const {
        const auto first = corner(point.field);
        const auto end = [&](int x) { return nav::node{leg.level, first.x + x, first.z + floor_field::leg_row}; };
        return world_.body({end(leg.back ? 4 : 0), end(leg.back ? 0 : 4)}, feet(point, height));
    }

    [[nodiscard]] static nav::direction corner(std::size_t field) {
        const int i = static_cast<int>(field);
        return {(i % per_row) * (floor_field::width + 1), (i / per_row) * (floor_field::depth + 1)};
    }

    [[nodiscard]] level_map sheet() const {
        level_map map(per_row * (floor_field::width + 1), rows * (floor_field::depth + 1), 2);
        map.cell = cell_;
        map.step = step_units * static_cast<double>(unit);
        map.body_height = body_.height();
        map.radius = body_.radius;
        map.lifts.assign(2, std::vector<float>(map.cells()));
        for (std::size_t i = 0; i < fields_.size(); ++i) {
            const auto first = corner(i);
            for (int z = 0; z < floor_field::depth; ++z)
                for (int x = 0; x < floor_field::width; ++x)
                    for (const int level : {0, 1}) {
                        const auto height = static_cast<float>(
                            fields_[i].height(level, {static_cast<double>(x), static_cast<double>(z)}));
                        const bool wall = fields_[i].narrow && x != floor_field::middle && z > floor_field::leg_row;
                        const auto has = wall ? kept::surface : fields_[i].at(level, z);
                        const auto layer = static_cast<std::size_t>(level);
                        map.lifts[layer][map.index(first.x + x, first.z + z)] =
                            static_cast<float>(fields_[i].lift(level, cell_, body_.radius));
                        if (has == kept::stand)
                            map.at({layer, first.x + x, first.z + z}) = height;
                        else if (has == kept::surface)
                            map.closed[{first.x + x, first.z + z}].push_back({height, 9.0F, 0});
                    }
        }
        return map;
    }

    [[nodiscard]] khaoz_nav_vector feet(const asked_point& point, float height) const {
        const auto first = corner(point.field);
        return world_.at(static_cast<float>((first.x + point.at.x + 0.5) * cell_), height,
                         static_cast<float>((first.z + point.at.z + 0.5) * cell_));
    }

    /// Every stand of a column has a height at rest at every point of it.
    void rest(std::vector<asked_point>& points) const {
        std::vector<khaoz_nav_rest_point> asked;
        std::vector<std::optional<float>*> answers;
        for (auto& point : points)
            for (const int level : {0, 1})
                if (fields_[point.field].at(level, point.z) == kept::stand) {
                    const auto first = corner(point.field);
                    const auto at = feet(point, 0.0F);
                    asked.push_back(
                        {at.x, at.z, world_.stand({level, first.x + floor_field::middle, first.z + point.z})});
                    answers.push_back(&point.rests.at(static_cast<std::size_t>(level)));
                }
        std::vector<khaoz_nav_rest> rests(asked.size());
        REQUIRE(khaoz_nav_rest_heights(world_.token(), asked.data(), static_cast<uint32_t>(asked.size()),
                                       rests.data()) == KHAOZ_OK);
        for (std::size_t i = 0; i < rests.size(); ++i) {
            REQUIRE(rests[i].state == KHAOZ_NAV_REST_FOUND);
            *answers[i] = rests[i].height;
        }
    }

    void add(const asked_point& point, std::vector<khaoz_nav_leg_body>& bodies, std::vector<expected>& right) const {
        const auto& field = fields_[point.field];
        for (const int floor : {0, 1}) {
            const auto& at_rest = point.rests.at(static_cast<std::size_t>(floor));
            if (at_rest) {
                add(point, {floor, *at_rest, true, false}, bodies, right);
                for (const float off : {-0.01F, 0.01F})
                    add(point, {floor, *at_rest + off, false, true}, bodies, right);
            }
            const bool room = floor == 1 || field.at(1, point.z) == kept::nothing || field.fits(point.at, cell_, body_);
            if (field.at(floor, point.z) == kept::nothing || !room)
                continue;
            const auto on_slope =
                static_cast<float>(field.height(floor, point.at) + field.lift(floor, cell_, body_.radius));
            if (!at_rest || std::abs(on_slope - *at_rest) > 1.0e-4F)
                add(point, {floor, on_slope, false, false}, bodies, right);
        }
    }
    void add(const asked_point& point, const body_height& body, std::vector<khaoz_nav_leg_body>& bodies,
             std::vector<expected>& right) const {
        const auto [floor, height, rests, beside] = body;
        const auto& field = fields_[point.field];
        bool near = false, on_edge = false;
        for (const auto& stand : point.rests)
            if (stand) {
                const float over = std::abs(*stand - height) - static_cast<float>(map_.step);
                near |= over <= 0.0F;
                on_edge |= std::abs(over) < 1.0e-4F;
            }
        for (const int leg : {0, 1}) {
            bool reached = field.at(leg, point.z) == kept::stand;
            for (int before = floor_field::leg_row; before < point.z; ++before)
                reached &= field.at(leg, before) == kept::stand;
            for (const bool back : {false, true}) {
                bodies.push_back(leg_body(point, {leg, back}, height));
                right.push_back({point.field, leg, floor, reached, rests, beside, near, on_edge});
            }
        }
    }

    void count(uint8_t said, const expected& at, const khaoz_nav_leg_body& body, field_counts& counts) const {
        const bool own = at.floor == at.leg;
        counts.sloping += static_cast<std::size_t>(!at.rests && !at.beside);
        counts.beside += static_cast<std::size_t>(own && at.reached && at.beside);
        if (said == nav_test::yes) {
            if (!own || !at.reached)
                report(counts.wrong_yes++, "yes", at, body);
        } else if (at.reached) {
            // On the very slope beside a wall a body is not where it would rest, so its own stand can refuse it.
            counts.sloping_refused += static_cast<std::size_t>(own && !at.rests && !at.beside);
            counts.beside_unsure += static_cast<std::size_t>(own && at.beside && said == nav_test::unsure);
            if ((at.rests && (own || said != nav_test::no)) || (at.beside && own && said == nav_test::no))
                report(counts.wrong_no++, "answer beside a stand of the level", at, body);
        } else if (!at.on_edge && said != (at.near ? nav_test::no : nav_test::unsure)) {
            report(counts.wrong_unsure++, "answer without a stand of the level", at, body);
        } else {
            counts.unsure += static_cast<std::size_t>(own && said == nav_test::unsure);
        }
    }

    void report(std::size_t before, const char* said, const expected& at, const khaoz_nav_leg_body& body) const {
        if (before >= 6)
            return;
        const auto& field = fields_[at.field];
        MESSAGE("wrong ", said, ": slope ", field.along_x, ", ", field.along_z, " between ", field.between, " apart ",
                field.apart, " lower ", static_cast<int>(field.lower), " upper ", static_cast<int>(field.upper),
                " strip ", field.strip, " leg on ", at.leg, " body on ", at.floor,
                std::string(at.rests ? " at rest" : " on the slope"), " narrow ", field.narrow, " cell ",
                (body.feet.x - world_.at(0.0F, 0.0F, 0.0F).x) / cell_ - static_cast<float>(corner(at.field).x), ", ",
                (body.feet.z - world_.at(0.0F, 0.0F, 0.0F).z) / cell_ - static_cast<float>(corner(at.field).z),
                " height ", body.feet.y / unit);
    }

    std::span<const floor_field> fields_;
    field_body body_;
    float cell_;
    level_map map_;
    nav_test::level_world world_;
};

/// Fields that leave the body its height between the floors everywhere, and more until it also fits on their slope.
std::vector<floor_field> fields_for(const field_body& body, bool tilted, bool all) {
    std::vector<floor_field> fields;
    const auto add = [&](floor_field field) {
        if (std::abs(field.along_z + field.apart) > step_units)
            return;
        constexpr int rows_after = floor_field::depth - floor_field::strip_row;
        const int least = body.room + std::abs(field.apart) * rows_after;
        const double more = field.lift(0, 0.25, body.radius) + field.lift(1, 0.25, body.radius);
        const int most = std::max(least + 2 + static_cast<int>(more / static_cast<double>(unit)), 3 * step_units);
        for (field.between = least; field.between <= most; field.between += all ? 1 : 5)
            for (field.lower = kept::stand; field.lower <= kept::nothing; field.lower = next(field.lower))
                for (field.upper = kept::stand; field.upper <= kept::nothing; field.upper = next(field.upper))
                    if (field.lower != kept::stand || field.upper != kept::stand)
                        fields.push_back(field);
    };
    const std::vector<int> tilts = !tilted ? std::vector{0} : all ? std::vector{-4, -2, 2, 4} : std::vector{-4, 4};
    // Mirrored along X a field is the same, so the long sweep has one half.
    for (int along_x = all ? 0 : -step_units; along_x <= step_units; along_x += all ? 1 : step_units)
        for (int along_z = -step_units; along_z <= step_units; along_z += all ? 1 : 4)
            for (const int apart : tilts)
                for (const int strip : {1, 2})
                    for (const bool narrow : {false, true})
                        if (all || narrow == (strip == 1))
                            add({along_x, along_z, 0, apart, {}, {}, strip, narrow});
    return fields;
}

/// A sweep says how many fields it has, so that none of them gets lost.
struct sweep {
    field_body body;
    bool tilted;
    std::size_t few, all;
};
constexpr std::array sweeps{sweep{{8, 0.15}, false, 960, 83232},  sweep{{8, 0.15}, true, 704, 107328},
                            sweep{{10, 0.2}, false, 720, 73440},  sweep{{10, 0.2}, true, 832, 116032},
                            sweep{{16, 0.2}, false, 608, 46688},  sweep{{16, 0.2}, true, 832, 113536},
                            sweep{{36, 0.25}, false, 688, 43200}, sweep{{36, 0.25}, true, 960, 132800}};

} // namespace

TEST_SUITE("nav_world_levels") {

    TEST_CASE("over two floors with columns that carry no stand no body is on the other floor") {
        // "8 0.25 1" goes through all tilted fields of the body with a room of 8 units, with cells of 0.25 m.
        const auto chosen = khaoz::test::env_value("KHAOZ_NAV_LEVEL_FIELDS");
        const bool all = !chosen.empty();
        int room = 0, tilt = 0;
        float size = 0.0F;
        std::istringstream(chosen) >> room >> size >> tilt;
        std::size_t swept = 0;
        for (const auto& [body, tilted, few, every] : sweeps)
            for (const float cell : {0.25F, 0.5F}) {
                if (all && (body.room != room || tilted != (tilt != 0) || cell != size))
                    continue;
                CAPTURE(body.room);
                CAPTURE(tilted);
                CAPTURE(cell);
                ++swept;
                const auto fields = fields_for(body, tilted, all);
                CHECK(fields.size() == (all ? every : few));
                field_counts counts;
                for (std::size_t first = 0; first < fields.size(); first += field_sheet::most) {
                    const auto some =
                        std::span(fields).subspan(first, std::min(field_sheet::most, fields.size() - first));
                    const field_sheet sheet(some, body, cell, {-7, 3});
                    sheet.ask(counts);
                    // Half a block further on, other fields lie at the borders of the blocks.
                    if (all || body.room < 36)
                        CHECK(sheet.far_from_rest() == field_sheet(some, body, cell, {25, 35}).far_from_rest());
                }
                CHECK(counts.wrong_yes == 0);
                CHECK(counts.wrong_no == 0);
                CHECK(counts.wrong_unsure == 0);
                CHECK(counts.unsure > 0);
                CHECK(counts.sloping > 0);
                CHECK(counts.beside > 0);
                // A body of common height has no other place so near.
                CHECK((counts.beside_unsure == 0 || body.room < 36));
                if (all)
                    std::cout << "FIELDS room " << body.room << " tilted " << tilted << " cell " << cell << " fields "
                              << fields.size() << " asked " << counts.asked << " wrong yes " << counts.wrong_yes
                              << " wrong no " << counts.wrong_no << " wrong unsure " << counts.wrong_unsure
                              << " unsure on the level " << counts.unsure << " on the slope beside a wall "
                              << counts.sloping << " refused by its own stand " << counts.sloping_refused
                              << " beside the height at rest " << counts.beside << " unsure " << counts.beside_unsure
                              << '\n';
            }
        CHECK(swept == (all ? 1 : 2 * sweeps.size()));
    }
}
