#include "map_ground_trace.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/ground_legacy.hpp"

#include <doctest/doctest.h>

#include <charconv>
#include <fstream>
#include <ostream>
#include <span>
#include <sstream>

using namespace map_ground_tests;
namespace map = khaoz::worlddata::map;

namespace {

std::vector<std::string> split(const std::string& text, char at) {
    std::vector<std::string> parts;
    std::string part;
    std::istringstream stream(text);
    while (std::getline(stream, part, at))
        parts.push_back(part);
    return parts;
}

struct fixture_file {
    std::string_view name;
    std::string_view header;
};

std::vector<std::vector<std::string>> fixture(const fixture_file& of) {
    std::ifstream file(std::string("fixtures/map/").append(of.name), std::ios::binary);
    REQUIRE(file.is_open());
    std::vector<std::vector<std::string>> rows;
    std::string line;
    while (std::getline(file, line)) {
        if (line.ends_with('\r'))
            line.pop_back();
        rows.push_back(split(line, '\t'));
    }
    REQUIRE(rows.size() > 1);
    std::string first;
    for (const auto& column : rows.front())
        first.append(first.empty() ? "" : "\t").append(column);
    REQUIRE(first == of.header);
    rows.erase(rows.begin());
    return rows;
}

template <typename T> T number(std::string_view text, int base = 10) {
    T value{};
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), value, base);
    REQUIRE(parsed.ec == std::errc{});
    REQUIRE(parsed.ptr == text.data() + text.size());
    return value;
}

map::exact_value fraction(const std::string& text) {
    const auto parts = split(text, '/');
    map::exact_value value;
    const auto denominator = parts.size() > 1 ? number<std::int64_t>(parts[1]) : 1;
    REQUIRE(map::exact_value::make(number<std::int64_t>(parts[0]), denominator, value) == map::exact_status::ok);
    return value;
}

ground_input input_of(const std::string& surface, const std::string& request) {
    const auto s = split(surface, ' ');
    const auto r = split(request, ' ');
    REQUIRE(s.size() == 10);
    REQUIRE(r.size() == 5);
    ground_input input;
    input.id = s[0];
    input.cell_top = number<int>(s[1]);
    input.cell_bottom = number<int>(s[2]);
    input.height_top = number<int>(s[3]);
    input.height_bottom = number<int>(s[4]);
    input.rows = number<int>(s[5]);
    input.datum = number<int>(s[6]);
    input.role = number<int>(s[7]);
    input.policy = number<int>(s[8]);
    input.priority = number<int>(s[9]);
    input.max_faces = number<std::uint32_t>(r[0]);
    input.logical = r[1] == "1";
    input.slot_x = number<std::int64_t>(r[2]);
    input.slot_z = number<std::int64_t>(r[3]);
    if (r[4] != "all") {
        const auto rows = split(r[4], '.');
        REQUIRE(rows.size() == 64);
        for (std::size_t i = 0; i < rows.size(); ++i)
            input.mask.rows[i] = number<std::uint64_t>(rows[i], 16);
    }
    return input;
}

std::string height_text(map::exact_value value) {
    auto text = std::to_string(value.numerator());
    if (value.denominator() != 1)
        text.append("/").append(std::to_string(value.denominator()));
    return text;
}

std::string height_answer(const map::ground_shape_view& shape, map::exact_xz point) {
    map::ground_answer answer{};
    map::ground_heights(shape, {&point, 1}, {&answer, 1});
    if (answer.status == map::answer_status::not_representable)
        return refused(map::ground_height_refusal(shape));
    if (answer.status == map::answer_status::none)
        return "none";
    return std::to_string(answer.face) + ":" + height_text(answer.height);
}

std::string cell_answer(const map::ground_shape_view& shape, std::int32_t cell, map::exact_xz point) {
    std::array<map::face_height, 4 * map::max_parent_children> found{};
    const auto answer = map::ground_cell_heights(shape, cell, point, found);
    if (answer.status == map::answer_status::not_representable)
        return "overflow";
    std::string reply;
    for (std::size_t i = 0; i < answer.count; ++i) {
        reply.append(reply.empty() ? "" : ",").append(std::to_string(found[i].face));
        reply.append(":").append(height_text(found[i].height));
    }
    return reply.empty() ? "none" : reply;
}

std::string shape_answer(const compiled_case& of, const std::string& kind, std::int32_t cell, int parent,
                         map::exact_xz point) {
    REQUIRE(of.shape() != nullptr);
    const auto& shape = of.shape()->data();
    if (kind == "meets")
        return map::ground_meets_height(shape, point.x, point.z) ? "1" : "0";
    if (kind == "child") {
        const auto answer = map::ground_parent_face(shape, {cell, static_cast<std::uint8_t>(parent)}, point);
        if (answer.status == map::answer_status::hit)
            return std::to_string(answer.face);
        return answer.status == map::answer_status::none ? "missing" : "overflow";
    }
    if (kind == "cell")
        return cell_answer(shape, cell, point);
    REQUIRE(kind == "at");
    return height_answer(shape, point);
}

/// A value of the frame, or its refusal, or the overflow that carries none.
template <typename T, typename Text> std::string lattice_text(const map::lattice_result<T>& of, Text text) {
    if (const auto* value = std::get_if<T>(&of))
        return text(*value);
    const auto* error = std::get_if<map::refusal>(&of);
    return error != nullptr ? refused(*error) : "overflow";
}

std::string numbers(std::initializer_list<std::int64_t> values) {
    std::string reply;
    for (const auto value : values)
        reply.append(reply.empty() ? "" : ",").append(std::to_string(value));
    return reply;
}

std::string frame_answer(const compiled_case& of, const std::string& kind, std::int32_t cell, int parent,
                         map::exact_xz point) {
    const auto surface = of.input.surface();
    const auto& frame = surface.frame;
    if (kind == "address")
        return lattice_text(map::address_of(frame, point),
                            [](const map::lattice_address& at) { return numbers({at.x, at.z, at.denominator}); });
    if (kind == "rect")
        return lattice_text(map::cell_rect(frame, {of.input.id, of.input.slot_x, of.input.slot_z}, cell),
                            [](const std::array<map::exact_xz, 2>& rect) {
                                return height_text(rect[0].x) + "," + height_text(rect[0].z) + "," +
                                       height_text(rect[1].x) + "," + height_text(rect[1].z);
                            });
    if (kind == "range") {
        map::exact_xz maximum;
        REQUIRE(map::exact_value::make(cell, 1, maximum.x) == map::exact_status::ok);
        REQUIRE(map::exact_value::make(parent, 1, maximum.z) == map::exact_status::ok);
        return lattice_text(map::cell_range(frame, point, maximum), [](const map::lattice_rect& box) {
            return numbers({box.min_x, box.min_z, box.max_x, box.max_z});
        });
    }
    if (kind == "legacy") {
        const auto answer = map::legacy_height_metres(surface, of.patch, point);
        if (answer.status == map::legacy_status::ok)
            return std::to_string(std::bit_cast<std::uint32_t>(answer.metres));
        return answer.status == map::legacy_status::overflow ? "overflow" : "argument";
    }
    if (const auto error = map::check_frame(frame))
        return refused(*error);
    if (kind == "under") {
        map::lattice_cell under{};
        if (map::cell_under(frame, point, under) != map::exact_status::ok)
            return "overflow";
        return numbers({under.x, under.z});
    }
    REQUIRE(kind == "locate");
    const khaoz::fp::FpScope scope;
    const map::support_grid grid(frame);
    const map::float_xz world{point.x.to_single(), point.z.to_single()};
    const auto at = grid.locate(scope, world);
    const auto inside = grid.local_in(scope, world, {cell, parent});
    return numbers({at.x, at.z, std::bit_cast<std::uint32_t>(at.local_x), std::bit_cast<std::uint32_t>(at.local_z),
                    std::bit_cast<std::uint32_t>(inside.x), std::bit_cast<std::uint32_t>(inside.z)});
}

/// Each query is "kind:cell:parent@x,z".
std::string query_answers(const compiled_case& of, const std::string& queries) {
    std::string reply;
    for (const auto& query : split(queries, ';')) {
        const auto parts = split(query, '@');
        REQUIRE(parts.size() == 2);
        const auto head = split(parts[0], ':');
        const auto values = split(parts[1], ',');
        REQUIRE(head.size() == 3);
        REQUIRE(values.size() == 2);
        const auto cell = number<std::int32_t>(head[1]);
        const auto parent = number<int>(head[2]);
        const map::exact_xz point{fraction(values[0]), fraction(values[1])};
        const bool of_shape = head[0] == "at" || head[0] == "cell" || head[0] == "child" || head[0] == "meets";
        reply.append("|").append(head[0]).append("=");
        reply.append(of_shape ? shape_answer(of, head[0], cell, parent, point)
                              : frame_answer(of, head[0], cell, parent, point));
    }
    return reply;
}

struct counted_group {
    theme of;
    std::string_view name;
    int count;
    int each;
};

constexpr std::array<counted_group, 9> shape_groups{{{theme::mixed, "shapes-Mixed", 6000, 0},
                                                     {theme::legacy, "shapes-Legacy", 3000, 0},
                                                     {theme::divided, "shapes-Divided", 4000, 0},
                                                     {theme::sizes, "shapes-Sizes", 4096, 0},
                                                     {theme::large, "shapes-Large", 8, 0},
                                                     {theme::far_away, "shapes-Far", 1500, 0},
                                                     {theme::heights, "shapes-Heights", 1000, 0},
                                                     {theme::masks, "shapes-Masks", 1000, 0},
                                                     {theme::refusals, "shapes-Refusals", 600, 0}}};

constexpr std::array<counted_group, 5> point_groups{{{theme::mixed, "points-Mixed", 2600, 90},
                                                     {theme::legacy, "points-Legacy", 1200, 80},
                                                     {theme::divided, "points-Divided", 1800, 80},
                                                     {theme::far_away, "points-Far", 900, 70},
                                                     {theme::heights, "points-Heights", 700, 70}}};

/// A patch whose cells rise to one side, all present with an underlay and an overlay.
ground_case tile(int width, int depth) {
    ground_case made;
    made.width = width;
    made.depth = depth;
    for (int z = 0; z <= depth; ++z) {
        for (int x = 0; x <= width; ++x)
            made.heights.push_back(x * 100 + z * 30 + x * z * 7);
    }
    for (int i = 0; i < width * depth; ++i)
        made.cells.insert(made.cells.end(), {1, 0, 2, 0, 0, 0, 0, 0});
    made.presence.assign(static_cast<std::size_t>((width * depth + 63) / 64), 0);
    for (int i = 0; i < width * depth; ++i)
        made.presence[static_cast<std::size_t>(i / 64)] |= std::uint64_t{1} << static_cast<unsigned>(i % 64);
    return made;
}

map::validated_ground validated(const map::ground_surface& surface, const compiled_case& of) {
    const auto checked = map::validate_ground(surface, of.patch);
    const auto* ground = std::get_if<map::validated_ground>(&checked);
    REQUIRE(ground != nullptr);
    return *ground;
}

std::string joined(const std::vector<std::string>& columns) {
    std::string row;
    for (const auto& column : columns)
        row.append(row.empty() ? "" : "\t").append(column);
    return row;
}

} // namespace

TEST_SUITE("map_ground") {
    TEST_CASE("directed ground cases keep shapes, answers and refusals" * doctest::test_suite("map_ground_seeds")) {
        words into;
        const auto rows = fixture({"ground-cases.tsv", "case\tsurface\trequest\tqueries\twire\tresult"});
        for (const auto& row : rows) {
            REQUIRE(row.size() == 6);
            CAPTURE(row[0]);
            if (row[0] == "shared-vertex") {
                CHECK(shared_vertex() == row[5]);
                continue;
            }
            const auto of = compile_case(input_of(row[1], row[2]), row[4]);
            auto reply = evaluate(of, into);
            if (row[3] != "-")
                reply += query_answers(of, row[3]);
            CHECK(reply == row[5]);
        }
    }

    TEST_CASE("seeded ground groups match managed results" * doctest::test_suite("map_ground_seeds")) {
        words into;
        const auto rows = fixture({"ground-groups.tsv", "group\tcount\titems\tkinds\tsha256"});
        REQUIRE(rows.size() == shape_groups.size() + point_groups.size() + 3);
        std::size_t next = 0;
        const auto matches = [&](const std::string& made) { CHECK(made == joined(rows[next++])); };
        int shapes = 0;
        for (const auto& item : shape_groups) {
            group result;
            long long faces = 0;
            for (int i = 0; i < item.count; ++i) {
                const auto made = make_case(item.of, i);
                const auto of = compile_case(made.input, made.wire());
                into.clear();
                std::optional<map::refusal_reason> reason;
                if (const auto* error = of.error()) {
                    into.text(refused(*error));
                    reason = error->reason;
                } else {
                    faces += static_cast<long long>(write_shape(of, into));
                }
                result.add(into.digest(), reason);
            }
            shapes += result.count();
            matches(result.row(item.name, faces));
        }
        long long points = 0;
        for (const auto& item : point_groups) {
            group result;
            long long asked = 0;
            for (int i = 0; i < item.count; ++i) {
                const auto made = make_case(item.of, i);
                const auto of = compile_case(made.input, made.wire());
                if (of.shape() == nullptr)
                    continue;
                into.clear();
                asked +=
                    run_points(of, item.each, random_source(0x706f696e74ULL + static_cast<std::uint64_t>(item.of), i),
                               into, result);
                result.add(into.digest());
            }
            points += asked;
            matches(result.row(item.name, asked));
        }
        matches(frames_row(20000, into));
        matches(legacy_row(20000, into));
        matches(tables_row(20000, into));
        CHECK(shapes >= 20000);
        CHECK(points >= 500000);
    }

    TEST_CASE("no answer goes past the memory the caller gave") {
        const auto made = tile(1, 1);
        const auto of = compile_case(made.input, made.wire());
        REQUIRE(of.shape() != nullptr);
        const auto& shape = of.shape()->data();
        const map::exact_xz middle{fraction("1/2"), fraction("1/2")};

        std::array<map::face_height, 2> faces{{{999, {}}, {999, {}}}};
        const auto cell = map::ground_cell_heights(shape, 0, middle, std::span(faces).first(1));
        CHECK(cell.count == 2);
        CHECK(faces[0].face == 0);
        CHECK(faces[1].face == 999);

        const std::array<map::exact_xz, 2> points{middle, middle};
        std::array<map::ground_answer, 2> answers{};
        answers[1].face = 999;
        map::ground_heights(shape, points, std::span(answers).first(1));
        CHECK(answers[0].status == map::answer_status::hit);
        CHECK(answers[1].face == 999);

        auto old = tile(2, 1);
        old.input.policy = 1;
        old.input.rows = 1;
        old.cells[0] = 0;
        old.cells[8] = 0;
        const auto tiles = compile_case(old.input, old.wire());
        const auto surface = tiles.input.surface();
        const auto ground = validated(surface, tiles);
        std::array<map::fallback_cell, 2> cells{};
        cells[1].slot_cell = -7;
        CHECK(map::list_fallback_cells(ground, map::cell_mask::all(), std::span(cells).first(1)) == 2);
        CHECK(cells[0].slot_cell == 0);
        CHECK(cells[1].slot_cell == -7);
    }

    TEST_CASE("a cell outside the patch or the slot counts for nothing") {
        auto made = tile(2, 2);
        made.min_x = 10;
        made.min_z = 20;
        const auto of = compile_case(made.input, made.wire());
        const auto surface = of.input.surface();
        const auto ground = validated(surface, of);
        CHECK(map::count_cell_faces(ground, map::slot_cell(11, 21)) == 2);
        for (const auto outside : {map::slot_cell(9, 21), map::slot_cell(12, 20), map::slot_cell(10, 19),
                                   map::slot_cell(10, 22), -1, 4096}) {
            CAPTURE(outside);
            CHECK(map::count_cell_faces(ground, outside) == 0);
        }

        map::cell_mask mask;
        CHECK_FALSE(mask.add(-1));
        CHECK_FALSE(mask.add(4096));
        CHECK_FALSE(mask.contains(-1));
        CHECK_FALSE(mask.contains(4096));
        CHECK(mask.add(4095));
        CHECK(mask.contains(4095));
        CHECK_FALSE(mask.contains(4094));
    }

    TEST_CASE("a ground without memory is refused") {
        const auto made = make_case(theme::mixed, 0);
        const auto of = compile_case(made.input, made.wire());
        REQUIRE(of.shape() != nullptr);
        const auto surface = of.input.surface();
        const auto validated = map::validate_ground(surface, of.patch);
        const auto* ground = std::get_if<map::validated_ground>(&validated);
        REQUIRE(ground != nullptr);
        const auto refused_shape = map::compile_ground(*ground, {}, *std::pmr::null_memory_resource());
        const auto* error = std::get_if<map::refusal>(&refused_shape);
        REQUIRE(error != nullptr);
        CHECK(error->reason == map::refusal_reason::out_of_memory);
    }
}
