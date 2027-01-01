#include "nav_level_world.hpp"
#include "worlddata/nav/descent_file.hpp"

#include <bit>
#include <cstring>
#include <functional>
#include <set>
#include <string>

using nav_test::level_map;
using nav_test::slope_records;
using nav_test::nav::direction;
using nav_test::nav::node;

namespace {

namespace nav = nav_test::nav;
using file_bytes = std::vector<std::byte>;

/// A slope between two levels of ground, with drops side by side down it and one over an edge.
level_map hillside() {
    level_map map(40, 24);
    for (int z = 0; z < map.height; ++z)
        for (int x = 0; x < map.width; ++x)
            map.at({0, x, z}) = x < 20 ? 3.0F : 0.0F;
    map.link(KHAOZ_NAV_LINK_DROP, {0, 17, 1}, {0, 22, 1});
    for (int z = 2; z < 9; ++z) {
        map.link(KHAOZ_NAV_LINK_DROP, {0, 10 + z, 4}, {0, 22, z});
        map.links.back().terrain = 1;
    }
    for (int x = 15; x < 19; ++x) {
        map.link(KHAOZ_NAV_LINK_DROP, {0, x, 18}, {0, x + 6, 20});
        map.links.back().terrain = 1;
    }
    return map;
}

/// One map with the records that a caller gives for it.
struct given_map {
    nav_test::held_map held;
    std::shared_ptr<const slope_records> records;

    given_map(const level_map& map, direction first, bool drifted)
        : given_map(map, first,
                    [drifted](const nav::map& owner) { return nav_test::make_up_records(owner, drifted); }) {}
    given_map(const level_map& map, direction first, const std::function<slope_records(const nav::map&)>& make)
        : held(map, first), records(std::make_shared<const slope_records>(make(*held.whole.bodies[0]->owner))) {
        held.whole.slopes = {records};
    }
    [[nodiscard]] nav::square_facts facts(direction square = {0, 0}) const {
        return held.whole.cut().square(square, 7);
    }
    [[nodiscard]] khaoz_nav_refusal refusal(direction square = {0, 0}) const {
        try {
            static_cast<void>(facts(square));
        } catch (const nav::piece_refused& refused) {
            return refused.detail;
        }
        return {};
    }
};

/// A face as both sides of an interface have to tell it. Solids go by their order in the record.
struct plain_face {
    int64_t address;
    std::array<int32_t, 3> numbers;
    std::array<uint32_t, 10> shape;
    std::string owner, installed;
    unsigned kind, ground, sets;
    std::vector<std::array<uint64_t, 3>> points;

    friend bool operator==(const plain_face&, const plain_face&) = default;
};

using owner_names = std::vector<std::pair<std::string, std::string>>;

std::vector<plain_face> plain(std::span<const khaoz_nav_descent_face> faces, const owner_names& owners, bool drifted,
                              std::span<const khaoz_nav_shape_point> points) {
    std::vector<khaoz_nav_descent_face> sorted(faces.begin(), faces.end());
    std::ranges::sort(sorted, [](const auto& a, const auto& b) {
        return std::tuple(b.ground, a.address, a.part) < std::tuple(a.ground, b.address, b.part);
    });
    std::vector<plain_face> result;
    std::vector<int64_t> solids;
    for (const auto& face : sorted) {
        if (face.ground == 0 && (solids.empty() || solids.back() != face.address))
            solids.push_back(face.address);
        const auto bits = [](float number) { return std::bit_cast<uint32_t>(number); };
        const auto name = [&](uint32_t owner) { return owners.at(owner).first + "|" + owners.at(owner).second; };
        plain_face row{face.ground != 0 ? face.address : static_cast<int64_t>(solids.size()),
                       {face.part, face.leaf, face.feature},
                       {bits(face.drift), bits(face.position.x), bits(face.position.y), bits(face.position.z),
                        bits(face.rotation[0]), bits(face.rotation[1]), bits(face.rotation[2]), bits(face.rotation[3]),
                        bits(face.radius), bits(face.half_length)},
                       name(face.owner),
                       name(face.installed_owner),
                       face.kind,
                       face.ground,
                       face.sets,
                       {}};
        for (const auto& point :
             points.subspan(face.first_point, face.point_count + (drifted && face.ground != 0 ? 3U : 0U)))
            row.points.push_back(
                {std::bit_cast<uint64_t>(point.x), std::bit_cast<uint64_t>(point.y), std::bit_cast<uint64_t>(point.z)});
        result.push_back(std::move(row));
    }
    return result;
}

/// What the call says about one drop, with room for everything.
struct read_record {
    std::vector<uint32_t> starts;
    std::vector<khaoz_nav_surface> surfaces;
    std::vector<khaoz_nav_descent_face> faces;
    std::vector<khaoz_nav_shape_point> points;
    std::vector<khaoz_nav_shape_owner> owners;
    std::vector<uint8_t> names, fringe;
    khaoz_nav_drop_rows rows{};

    read_record(khaoz_worldstore_token view, khaoz_nav_stand from, khaoz_nav_stand to) {
        rows.byte_size = sizeof(rows);
        rows.abi_version = khaoz_native_abi_version();
        rows.from = from;
        rows.to = to;
        REQUIRE(khaoz_nav_world_read_drop(view, &rows) == KHAOZ_OK);
        REQUIRE(rows.verdict.verdict == nav_test::yes);
        auto& record = rows.descent;
        starts.resize(rows.starts_needed);
        surfaces.resize(rows.surfaces_needed);
        faces.resize(record.faces_needed);
        points.resize(record.points_needed);
        owners.resize(record.owners_needed);
        names.resize(record.names_needed);
        fringe.resize(record.fringe_needed);
        rows.starts = starts.data();
        rows.surfaces = surfaces.data();
        record.faces = faces.data();
        record.points = points.data();
        record.owners = owners.data();
        record.names = names.data();
        record.fringe = fringe.data();
        rows.start_capacity = rows.starts_needed;
        rows.surface_capacity = rows.surfaces_needed;
        record.face_capacity = record.faces_needed;
        record.point_capacity = record.points_needed;
        record.owner_capacity = record.owners_needed;
        record.name_capacity = record.names_needed;
        record.fringe_capacity = record.fringe_needed;
        REQUIRE(khaoz_nav_world_read_drop(view, &rows) == KHAOZ_OK);
    }
    [[nodiscard]] owner_names named() const {
        owner_names result;
        auto letter = names.begin();
        const auto next = [&](uint32_t bytes) {
            const auto from = letter;
            letter += bytes;
            return std::string(from, letter);
        };
        for (const auto& owner : owners) {
            auto world = next(owner.world_bytes);
            result.emplace_back(std::move(world), next(owner.local_bytes));
        }
        CHECK(letter == names.end());
        return result;
    }
};

khaoz_nav_refusal read_refusal(const file_bytes& file, const nav::square_expected& expected) {
    try {
        static_cast<void>(nav::read_square(file, expected));
    } catch (const nav::piece_refused& refused) {
        return refused.detail;
    }
    return {};
}

/// Changes the one section of records of a file with one body, which is its last, under a right hash.
file_bytes with_section(const file_bytes& file, std::span<const std::byte> section) {
    constexpr std::size_t last = nav::lengths_offset + 4 * (nav::shared_sections + nav::body_sections - 1);
    uint32_t length = 0;
    std::memcpy(&length, file.data() + last, sizeof(length));
    file_bytes changed(file.begin(), file.end() - static_cast<std::ptrdiff_t>(length));
    changed.insert(changed.end(), section.begin(), section.end());
    const auto set = [&](std::size_t at, std::size_t value) {
        const auto number = static_cast<uint32_t>(value);
        std::memcpy(changed.data() + at, &number, sizeof(number));
    };
    set(last, section.size());
    set(nav::hash_offset - 4, changed.size());
    std::ranges::copy(nav::square_hash(changed), changed.begin() + nav::hash_offset);
    return changed;
}
std::span<const std::byte> section_of(const file_bytes& file) {
    uint32_t length = 0;
    std::memcpy(&length, file.data() + nav::lengths_offset + 4 * (nav::shared_sections + nav::body_sections - 1),
                sizeof(length));
    return std::span(file).last(length);
}

/// Reads the records of a file with one body alone, into facts that have everything else.
class section_reader {
  public:
    explicit section_reader(nav::square_facts facts) : facts_(std::move(facts)) {}

    /// The bytes are copied, so that a sanitizer sees a look past their end.
    [[nodiscard]] khaoz_nav_refusal read(std::span<const std::byte> records) {
        const file_bytes bytes(records.begin(), records.end());
        facts_.names.clear();
        for (auto& block : facts_.blocks)
            block.bodies[0].descents = {};
        try {
            nav::byte_source input(bytes, {KHAOZ_NAV_PIECE_DESCENTS});
            nav::read_descents(input, facts_);
            input.end();
            nav::check_descents(facts_, 0, KHAOZ_NAV_PIECE_DESCENTS);
        } catch (const nav::piece_refused& refused) {
            return refused.detail;
        }
        return {};
    }
    [[nodiscard]] file_bytes written() const {
        nav::byte_sink sink;
        nav::write_descents(sink, facts_, 0);
        return sink.data();
    }

  private:
    nav::square_facts facts_;
};

/// The same records told in another way: the last drop first, its faces backwards, other numbers for the solids, points
/// and owners in another order.
slope_records told_otherwise(const slope_records& records) {
    slope_records other;
    other.drifted = records.drifted;
    other.owners = {records.owners.rbegin(), records.owners.rend()};
    other.owners.push_back(records.owners.front());
    const auto owner = [&](uint32_t number) { return static_cast<uint32_t>(records.owners.size()) - 1 - number; };
    for (auto drop = records.drops.rbegin(); drop != records.drops.rend(); ++drop) {
        auto& next = other.drops.emplace_back(*drop);
        next.first_face = static_cast<uint32_t>(other.faces.size());
        next.first_fringe = static_cast<uint32_t>(other.fringe.size());
        const auto fringe = records.fringe_of(*drop);
        other.fringe.insert(other.fringe.end(), fringe.begin(), fringe.end());
        const auto faces = records.faces_of(*drop);
        for (auto face = faces.rbegin(); face != faces.rend(); ++face) {
            auto& row = other.faces.emplace_back(*face);
            if (row.ground == 0)
                row.address = 2 * row.address + 11;
            row.owner = owner(row.owner);
            row.installed_owner = owner(row.installed_owner);
            row.first_point = static_cast<uint32_t>(other.points.size());
            const auto points = records.points_of(*face);
            other.points.insert(other.points.end(), points.begin(), points.end());
        }
    }
    return other;
}

/// Gives a drop balls on its way until it has this many faces. Each of them is a solid of its own.
void fill_up(slope_records& records, khaoz_nav_descent& drop, std::size_t faces) {
    const auto given = records.faces_of(drop);
    std::vector<khaoz_nav_descent_face> own(given.begin(), given.end());
    auto ball = *std::ranges::find(records.faces, KHAOZ_NAV_FACE_SPHERE, &khaoz_nav_descent_face::kind);
    while (own.size() < faces) {
        ball.address = int64_t{1'000'000} * drop.from_x + static_cast<int64_t>(own.size());
        own.push_back(ball);
    }
    drop.first_face = static_cast<uint32_t>(records.faces.size());
    drop.face_count = static_cast<uint32_t>(own.size());
    records.faces.insert(records.faces.end(), own.begin(), own.end());
}

} // namespace

TEST_SUITE("nav_descents") {
    TEST_CASE("the record of a drop comes back as it was given, wherever the map is cut") {
        const auto map = hillside();
        for (const bool drifted : {false, true})
            for (const auto first : {direction{0, 0}, direction{47, 60}, direction{-20, 252}}) {
                CAPTURE(drifted);
                CAPTURE(first.x);
                const given_map given(map, first, drifted);
                REQUIRE(given.records->drops.size() == 11);
                const nav_test::world_token world(nav_test::cut_and_read(given.held.whole));
                for (const auto& drop : given.records->drops) {
                    CAPTURE(drop.from_x);
                    const khaoz_nav_stand from{drop.from_x + first.x, drop.from_z + first.z, 0};
                    const khaoz_nav_stand to{drop.to_x + first.x, drop.to_z + first.z, 0};
                    const read_record read(world.value(), from, to);
                    const auto& record = read.rows.descent;
                    CHECK(read.rows.kind == KHAOZ_NAV_DROP_SLOPE);
                    CHECK(record.drifted == static_cast<uint32_t>(drifted));
                    CHECK(record.way.x == drop.way.x + first.x);
                    CHECK(record.way.z == drop.way.z + first.z);
                    CHECK(record.way.width == drop.way.width);
                    CHECK(record.way.height == drop.way.height);
                    CHECK(std::ranges::equal(read.fringe, given.records->fringe_of(drop)));
                    CHECK(plain(read.faces, read.named(), drifted, read.points) ==
                          plain(given.records->faces_of(drop), given.records->owners, drifted, given.records->points));
                }
                const read_record edge(world.value(), {17 + first.x, 1 + first.z, 0}, {22 + first.x, 1 + first.z, 0});
                CHECK(edge.rows.kind == KHAOZ_NAV_DROP_EDGE);
                CHECK(edge.faces.empty());
                CHECK(edge.fringe.empty());
                CHECK(edge.rows.descent.way.width == 0);
            }
    }

    TEST_CASE("a face that several drops pass stands once, and how a caller tells it changes nothing") {
        for (const bool drifted : {false, true}) {
            const given_map given(hillside(), {3, 5}, drifted);
            const given_map other(hillside(), {3, 5}, [drifted](const nav::map& owner) {
                return told_otherwise(nav_test::make_up_records(owner, drifted));
            });
            const auto facts = given.facts();
            CHECK(nav::write_square(facts) == nav::write_square(other.facts()));
            const auto& records = facts.blocks[0].bodies[0].descents;
            CHECK(records.ways.size() == 11);
            CHECK(records.uses.size() == given.records->faces.size());
            std::set<std::tuple<uint8_t, int64_t, int32_t>> names;
            for (const auto& face : given.records->faces)
                names.emplace(face.ground, face.address, face.part);
            CHECK(records.faces.size() == names.size());
            CHECK(names.size() < records.uses.size());
            CHECK(facts.names[0].owners.size() == (drifted ? 3 : 2));
            // An old block that a body holds keeps its records too, so they have to count.
            const auto weight = [](const nav::square_facts& of) {
                const auto block = nav::make_blocks(of, 1).front();
                return block->storage_bytes() + block->source().storage_bytes();
            };
            auto without = facts;
            without.names[0].owners = {};
            CHECK(weight(facts) >= weight(without) + facts.names[0].owners.size() * sizeof(nav::shape_owner));
            without = facts;
            without.blocks[0].bodies[0].descents = {};
            CHECK(weight(facts) >= weight(without) + records.faces.size() * sizeof(nav::descent_face) +
                                       records.points.size() * sizeof(khaoz_nav_shape_point));
        }
    }

    TEST_CASE("a square without a drop down a slope keeps only how a drop is tried out") {
        auto map = hillside();
        std::erase_if(map.links, [](const khaoz_nav_link& link) { return link.terrain != 0; });
        // What leads down a slope beside the drop over an edge, and is none, has no record either.
        map.link(KHAOZ_NAV_LINK_HOP, {0, 17, 1}, {0, 22, 1});
        map.links.back().terrain = 1;
        const given_map given(map, {0, 0}, true);
        const auto file = nav::write_square(given.facts());
        CHECK(section_of(file).size() == sizeof(khaoz_nav_drop_trial));
    }

    TEST_CASE("a record that no drop has and a drop without its record are refused where they are") {
        const auto map = hillside();
        const direction first{200, 10};
        const auto refused = [&](const std::function<void(slope_records&)>& change, direction column, uint32_t reason) {
            const given_map given(map, first, [&](const nav::map& owner) {
                auto records = nav_test::make_up_records(owner, false);
                change(records);
                return records;
            });
            const auto refusal = given.refusal();
            CHECK(refusal.reason == reason);
            CHECK(refusal.section == KHAOZ_NAV_PIECE_MAP);
            CHECK(refusal.x == column.x);
            CHECK(refusal.z == column.z);
        };
        constexpr uint32_t no_record = KHAOZ_NAV_PIECE_REASON_DESCENT;
        refused([](auto& records) { records.drops.erase(records.drops.begin() + 2); }, {214, 14}, no_record);
        refused([](auto& records) { records.drops.push_back(records.drops[2]); }, {214, 14}, no_record);
        // The drop over an edge, a place without a link, and a cell where nobody stands or that the map does not have.
        const auto adds = [](direction from, int32_t to_x) {
            return [=](slope_records& records) {
                auto drop = records.drops[0];
                drop.from_x = from.x;
                drop.from_z = from.z;
                drop.to_x = to_x;
                drop.to_z = from.z;
                records.drops.push_back(drop);
            };
        };
        refused(adds({17, 1}, 22), {217, 11}, no_record);
        refused(adds({3, 9}, 22), {203, 19}, no_record);
        refused(adds({17, 1}, 99), {217, 11}, no_record);
        refused(adds({-1, 1}, 22), {0, 0}, no_record);

        // A drop that starts in the next square has its record there.
        auto wide = map;
        wide.links.clear();
        for (const int x : {19, 18}) {
            wide.link(KHAOZ_NAV_LINK_DROP, {0, x, 4}, {0, 22, 4});
            wide.links.back().terrain = 1;
        }
        const given_map cut(wide, {237, 10}, false);
        CHECK(cut.facts({0, 0}).blocks[3].bodies[0].descents.ways.size() == 1);
        CHECK(cut.facts({1, 0}).blocks[0].bodies[0].descents.ways.size() == 1);
    }

    TEST_CASE("a record that says what no bake finds is refused for it") {
        const given_map given(hillside(), {0, 0}, true);
        const auto good = given.facts();
        const auto expected = nav_test::expected_of(good);
        REQUIRE(read_refusal(nav::write_square(good), expected).present == 0);
        struct place {
            int32_t x, z;
        };
        using reason_code = khaoz_nav_piece_reason;
        const auto refuses = [&](reason_code reason, const char* what, auto change, place at = {0, 0}) {
            INFO(std::string(what));
            auto changed = good;
            change(changed.blocks[0].bodies[0].descents, changed.names[0]);
            const auto refusal = read_refusal(nav::write_square(changed), expected);
            CHECK(refusal.reason == static_cast<uint32_t>(reason));
            CHECK(refusal.section == KHAOZ_NAV_PIECE_DESCENTS);
            CHECK(refusal.x == at.x);
            CHECK(refusal.z == at.z);
        };
        // The first record belongs to the drop from column 12, 4. It passes a solid.
        constexpr place source{12, 4};
        const auto& facts = good.blocks[0].bodies[0].descents;
        const auto first_of = [&](auto wanted) {
            return static_cast<std::size_t>(std::ranges::find_if(facts.faces, wanted) - facts.faces.begin());
        };
        const auto polygon = first_of([](const auto& face) { return face.kind == KHAOZ_NAV_FACE_POLYGON; });
        const auto ball = first_of([](const auto& face) { return face.kind == KHAOZ_NAV_FACE_SPHERE; });
        REQUIRE(polygon < facts.faces.size());
        REQUIRE(ball < facts.faces.size());
        const auto use_of = [&](unsigned sets) {
            const auto uses = facts.uses_of(facts.ways[0]);
            const auto found = std::ranges::find_if(uses, [&](const auto& use) { return use.sets == sets; });
            REQUIRE(found != uses.end());
            return static_cast<std::size_t>(found - uses.begin());
        };
        constexpr unsigned way = KHAOZ_NAV_FACE_ON_WAY;
        const auto steep = use_of(way | KHAOZ_NAV_FACE_STEEP);
        const auto landing = use_of(way | KHAOZ_NAV_FACE_LANDING | KHAOZ_NAV_FACE_TARGET);
        const auto above = use_of(way | KHAOZ_NAV_FACE_UPPER);
        const auto beside = use_of(0);
        const auto round = facts.uses_of(facts.ways[0]).size() - 1;
        REQUIRE(facts.faces[facts.uses_of(facts.ways[0])[round].face].corners == 0);

        constexpr auto value = KHAOZ_NAV_PIECE_REASON_VALUE;
        constexpr auto order = KHAOZ_NAV_PIECE_REASON_ORDER;
        constexpr float endless = std::numeric_limits<float>::infinity();
        refuses(KHAOZ_NAV_PIECE_REASON_DESCENT, "a drop without its record",
                [](auto& own, auto&) {
                    own.uses.resize(own.ways.back().first_use);
                    own.fringe.resize(own.ways.back().first_fringe);
                    own.ways.pop_back();
                },
                {18, 18});
        refuses(KHAOZ_NAV_PIECE_REASON_DESCENT, "a record too many", [](auto& own, auto&) {
            own.ways.push_back(own.ways.back());
            auto& added = own.ways.back();
            const auto uses = std::vector(own.uses_of(added).begin(), own.uses_of(added).end());
            const auto bits = std::vector(own.fringe_of(added).begin(), own.fringe_of(added).end());
            own.uses.insert(own.uses.end(), uses.begin(), uses.end());
            own.fringe.insert(own.fringe.end(), bits.begin(), bits.end());
        });
        refuses(KHAOZ_NAV_PIECE_REASON_DESCENT, "no record at all", [](auto& own, auto&) { own = {}; }, source);

        refuses(value, "a corner that is not finite", [&](auto& own, auto&) { own.points[1].y = endless; });
        refuses(value, "a corner that is not a number",
                [&](auto& own, auto&) { own.points[1].x = std::numeric_limits<double>::quiet_NaN(); });
        refuses(value, "a corner that is not there", [&](auto& own, auto&) { own.corners[4] = 60'000; });
        refuses(value, "a face of no kind", [&](auto& own, auto&) { own.faces[ball].kind = 5; });
        refuses(value, "round ground", [&](auto& own, auto&) {
            own.faces[ball].ground = true;
            own.corners.insert(own.corners.end(), 3, 0);
        });
        refuses(value, "a side with two corners", [&](auto& own, auto&) {
            own.faces[polygon].corners -= 2;
            own.faces[polygon + 1].corners += 2;
        });
        refuses(value, "a part below zero", [&](auto& own, auto&) { own.faces[0].part = -1; });
        refuses(value, "a drift below zero", [&](auto& own, auto&) { own.faces[0].drift = -0.001F; });
        refuses(value, "a drift without end", [&](auto& own, auto&) { own.faces[0].drift = endless; });
        refuses(value, "an owner that is not there", [&](auto& own, auto&) { own.faces[0].owner = 9; });
        refuses(value, "an owner among the shapes that is not there",
                [&](auto& own, auto&) { own.faces[0].installed_owner = 9; });
        refuses(value, "an owner without a name", [&](auto&, auto& names) { names.owners[0].world = " \t"; });
        refuses(value, "an owner without a second name", [&](auto&, auto& names) { names.owners[0].local.clear(); });
        struct named_bytes {
            const char *what, *text;
        };
        for (const auto& [what, text] : {named_bytes{"a name of wide spaces", "\xc2\xa0\xe3\x80\x80"},
                                         {"a byte that goes on nothing", "rock\x80"},
                                         {"a character without its end", "rock\xe2\x82"},
                                         {"a letter within a character", "\xe2\x82r"},
                                         {"a zero in two bytes", "\xc0\x80"},
                                         {"a zero in three bytes", "\xe0\x80\x80"},
                                         {"half of a pair", "\xed\xa0\x80"},
                                         {"a character past the last", "\xf4\x90\x80\x80"},
                                         {"a character of five bytes", "\xf8\x88\x80\x80\x80"},
                                         {"a byte that is none", "\xff"}}) {
            refuses(value, what, [&, text = text](auto&, auto& names) { names.owners[0].world = text; });
            refuses(value, what, [&, text = text](auto&, auto& names) { names.owners[0].local = text; });
        }
        // Letters beside spaces, of two, three and four bytes, and a control character.
        for (const std::string_view text : {" \xc2\xa0r", "\xc3\xa9", "\xe2\x82\xac", "\xf0\x9f\x8c\x8b", "\x01"}) {
            CAPTURE(text.size());
            auto other = good;
            for (auto& owner : other.names[0].owners)
                owner.world = text;
            CHECK(read_refusal(nav::write_square(other), expected).present == 0);
        }
        refuses(value, "a place that is not finite", [&](auto& own, auto&) { own.rounds[0].position.x = endless; });
        refuses(value, "no rotation", [&](auto& own, auto&) { own.rounds[0].rotation = {}; });
        refuses(value, "a rotation that is not finite", [&](auto& own, auto&) { own.rounds[0].rotation[1] = endless; });
        refuses(value, "a radius of zero", [&](auto& own, auto&) { own.rounds[0].radius = 0.0F; });
        refuses(value, "a radius without end", [&](auto& own, auto&) { own.rounds[0].radius = endless; });
        refuses(value, "a length below zero", [&](auto& own, auto&) { own.rounds[1].half_length = -1.0F; });
        refuses(value, "a ball with a length", [&](auto& own, auto&) {
            std::size_t round = 0;
            for (std::size_t i = 0; i < ball; ++i)
                round += own.faces[i].corners == 0;
            own.rounds[round].half_length = 0.5F;
        });

        const auto sets = [&](std::size_t use, unsigned bits) {
            return [use, bits](nav::descent_facts& own, nav::descent_names&) {
                own.uses[own.ways[0].first_use + use].sets = static_cast<uint8_t>(bits);
            };
        };
        refuses(value, "an unknown set", sets(steep, way | KHAOZ_NAV_FACE_STEEP | 64U), source);
        refuses(value, "nothing steep", sets(steep, way), source);
        refuses(value, "no target", sets(landing, way | KHAOZ_NAV_FACE_LANDING), source);
        refuses(value, "a target beside the landing", sets(steep, way | KHAOZ_NAV_FACE_STEEP | KHAOZ_NAV_FACE_TARGET),
                source);
        refuses(value, "a source that is not above",
                sets(landing, way | KHAOZ_NAV_FACE_LANDING | KHAOZ_NAV_FACE_TARGET | KHAOZ_NAV_FACE_SOURCE), source);
        refuses(value, "steep and above", sets(above, way | KHAOZ_NAV_FACE_UPPER | KHAOZ_NAV_FACE_STEEP), source);
        refuses(value, "ground beside the way", sets(above, 0), source);
        refuses(value, "above without the way", sets(above, KHAOZ_NAV_FACE_UPPER), source);
        refuses(value, "a side of a solid to stand on", sets(beside, way | KHAOZ_NAV_FACE_UPPER), source);
        refuses(value, "a solid with no side on the way", sets(beside - 1, 0), source);
        refuses(value, "a round solid beside the way", sets(round, 0), source);
        refuses(
            value, "a solid without one of its sides",
            [&](auto& own, auto&) {
                own.uses.erase(own.uses.begin() + static_cast<std::ptrdiff_t>(own.ways[0].first_use + beside));
                --own.ways[0].use_count;
            },
            source);
        refuses(
            value, "a face that is not there",
            [&](auto& own, auto&) { own.uses[own.ways[0].use_count - 1].face = 4096; }, source);
        refuses(value, "columns without the source", [&](auto& own, auto&) { own.ways[0].x = 1; }, source);
        refuses(
            value, "columns without the landing",
            [&](auto& own, auto&) {
                // Two columns less than the landing takes, and as many bytes as before.
                auto& own_way = own.ways[0];
                own_way.x = static_cast<int16_t>(own_way.x - 3);
            },
            source);

        refuses(order, "the same point twice", [&](auto& own, auto&) { own.points[1] = own.points[0]; });
        refuses(order, "a point that no face has", [&](auto& own, auto&) { own.points.push_back({1.0, 77.0, 3.0}); });
        refuses(order, "points in another order", [&](auto& own, auto&) {
            std::swap(own.points[0], own.points[1]);
            for (auto& corner : own.corners)
                corner = static_cast<uint16_t>(corner < 2 ? 1 - corner : corner);
        });
        refuses(order, "two faces in the wrong order",
                [&](auto& own, auto&) { own.faces[0].address += 40'000'000'000; });
        refuses(order, "two faces of one name", [&](auto& own, auto&) {
            own.faces[1].address = own.faces[0].address;
            own.faces[1].part = own.faces[0].part;
            own.faces[1].owner = own.faces[0].owner;
        });
        refuses(order, "a solid left out", [&](auto& own, auto&) { ++own.faces.back().address; });
        refuses(order, "two sides of one name", [&](auto& own, auto&) { own.faces[polygon + 1].part = 0; });
        refuses(order, "a face twice in a record", [&](auto& own, auto&) { own.uses[1] = own.uses[0]; }, source);
        refuses(order, "a face that no record has", [&](auto& own, auto&) {
            auto face = own.faces[ball];
            face.address = own.faces.back().address + 1;
            own.faces.push_back(face);
            own.rounds.push_back(own.rounds.back());
        });
        refuses(
            order, "a bit behind the last column",
            [&](auto& own, auto&) {
                const auto& own_way = own.ways[0];
                REQUIRE(own_way.width * own_way.height % 8 != 0);
                own.fringe[own_way.fringe_bytes() - 1] |= uint8_t{0x80};
            },
            source);
        refuses(order, "an owner that no face has", [&](auto&, auto& names) { names.owners.push_back({"z", "z"}); });
        refuses(order, "an owner twice", [&](auto&, auto& names) { names.owners[1] = names.owners[0]; });
        refuses(order, "owners in the wrong order",
                [&](auto&, auto& names) { std::swap(names.owners[0], names.owners[1]); });
        refuses(KHAOZ_NAV_PIECE_REASON_COUNT, "more faces than a block takes", [&](auto& own, auto&) {
            while (own.faces.size() <= nav::block_faces_limit) {
                own.faces.push_back(own.faces[ball]);
                own.rounds.push_back(own.rounds.back());
            }
        });
        const auto too_many = [](nav::descent_facts& own) {
            auto& last = own.ways.back();
            last.use_count = nav::drop_faces_limit + 1;
            own.uses.resize(last.first_use + last.use_count, own.uses.back());
        };
        refuses(KHAOZ_NAV_PIECE_REASON_COUNT, "more faces than a drop takes", [&](auto& own, auto&) { too_many(own); });
        // The count alone is enough, and nothing is read by it.
        auto changed = good;
        auto& own = changed.blocks[0].bodies[0].descents;
        too_many(own);
        const auto file = nav::write_square(changed);
        const auto section = section_of(file);
        const auto by_count = own.uses.size() * 3 + own.fringe.size();
        CHECK(read_refusal(with_section(file, section.first(section.size() - by_count)), expected).reason ==
              KHAOZ_NAV_PIECE_REASON_COUNT);
    }

    TEST_CASE("each of two drops under a mesh has the triangles over its own way alone") {
        const std::function<slope_records(const nav::map&)> meshed = [](const nav::map& owner) {
            auto records = nav_test::make_up_records(owner, false);
            for (std::size_t which = 0; which < 2; ++which) {
                auto& drop = records.drops[which];
                const auto own = records.faces_of(drop);
                std::vector<khaoz_nav_descent_face> faces(own.begin(), own.end());
                auto triangle = *std::ranges::find(records.faces, uint8_t{1}, &khaoz_nav_descent_face::ground);
                triangle.address = 77'000'000;
                triangle.ground = 0;
                triangle.sets = KHAOZ_NAV_FACE_ON_WAY;
                for (const int32_t part : {0, 1}) {
                    triangle.part = static_cast<int32_t>(which) + part;
                    faces.push_back(triangle);
                }
                drop.first_face = static_cast<uint32_t>(records.faces.size());
                drop.face_count = static_cast<uint32_t>(faces.size());
                records.faces.insert(records.faces.end(), faces.begin(), faces.end());
            }
            return records;
        };
        const given_map given(hillside(), {0, 0}, meshed);
        REQUIRE(given.refusal().present == 0);
        const auto facts = given.facts();
        CHECK(std::ranges::count_if(facts.blocks[0].bodies[0].descents.faces, [](const auto& face) {
                  return !face.ground && face.kind == KHAOZ_NAV_FACE_TRIANGLE;
              }) == 3);
        CHECK(read_refusal(nav::write_square(facts), nav_test::expected_of(facts)).present == 0);
    }

    TEST_CASE("a drop takes as many faces as the limit says and a block as well, and not one more") {
        const auto faces_with = [](const std::function<void(slope_records&)>& change) {
            return given_map(hillside(), {0, 0}, [&](const nav::map& owner) {
                auto records = nav_test::make_up_records(owner, false);
                change(records);
                return records;
            });
        };
        struct face_counts {
            std::size_t block, drop;
        };
        const auto goes_through = [](const given_map& given, face_counts faces) {
            REQUIRE(given.refusal().present == 0);
            const auto facts = given.facts();
            const auto& own = facts.blocks[0].bodies[0].descents;
            CHECK(own.faces.size() == faces.block);
            CHECK(own.ways[0].use_count == faces.drop);
            CHECK(read_refusal(nav::write_square(facts), nav_test::expected_of(facts)).present == 0);
        };
        const auto few = faces_with([](auto&) {}).facts().blocks[0].bodies[0].descents.faces.size();
        const auto of_a_drop = [&](std::size_t faces) {
            return faces_with([faces](auto& records) { fill_up(records, records.drops[0], faces); });
        };
        const auto own = of_a_drop(0).facts().blocks[0].bodies[0].descents.ways[0].use_count;
        goes_through(of_a_drop(1024), {few + 1024 - own, 1024});
        const auto refused = of_a_drop(1025).refusal();
        CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_COUNT);
        CHECK(refused.x == 12);
        CHECK(refused.z == 4);
        // The count comes first, so nobody puts the faces of such a drop together.
        const auto torn = faces_with([](auto& records) {
            fill_up(records, records.drops[0], 1025);
            records.faces.back() = records.faces[records.faces.size() - 2];
            records.faces.back().radius *= 2.0F;
        });
        CHECK(torn.refusal().reason == KHAOZ_NAV_PIECE_REASON_COUNT);

        const auto of_a_block = [&](std::size_t faces) {
            return faces_with([&, faces](auto& records) {
                auto left = faces - few;
                for (auto& drop : records.drops) {
                    const auto more = std::min(left, nav::drop_faces_limit - drop.face_count);
                    fill_up(records, drop, drop.face_count + more);
                    left -= more;
                }
            });
        };
        goes_through(of_a_block(4096), {4096, 1024});
        CHECK(of_a_block(4097).refusal().reason == KHAOZ_NAV_PIECE_REASON_COUNT);
    }

    TEST_CASE("a broken section of records gives no facts that write another one, and nothing reads past its end") {
        auto map = hillside();
        map.links.erase(map.links.begin() + 2, map.links.end());
        for (const bool drifted : {false, true}) {
            CAPTURE(drifted);
            const given_map given(map, {0, 0}, drifted);
            const auto good = given.facts();
            const auto expected = nav_test::expected_of(good);
            const auto file = nav::write_square(good);
            const auto section = section_of(file);
            REQUIRE(with_section(file, section) == file);
            const auto records = section.subspan(sizeof(khaoz_nav_drop_trial));
            REQUIRE(records.size() < 1500);
            section_reader reader(good);
            REQUIRE(reader.read(records).present == 0);
            REQUIRE(std::ranges::equal(reader.written(), records));
            for (std::size_t size = 0; size < records.size(); ++size) {
                CAPTURE(size);
                // Without anything the section is whole, and the drop lacks its record.
                const auto reason = size == 0 ? KHAOZ_NAV_PIECE_REASON_DESCENT : KHAOZ_NAV_PIECE_REASON_LENGTH;
                CHECK(reader.read(records.first(size)).reason == static_cast<uint32_t>(reason));
                if (size % 97 == 0)
                    CHECK(read_refusal(with_section(file, section.first(size + sizeof(khaoz_nav_drop_trial))), expected)
                              .reason == static_cast<uint32_t>(reason));
            }
            file_bytes longer(records.begin(), records.end());
            longer.push_back({});
            CHECK(reader.read(longer).reason == KHAOZ_NAV_PIECE_REASON_LENGTH);
            std::size_t refused = 0;
            for (std::size_t at = 0; at < records.size(); ++at)
                for (const unsigned turned : {1U, 0x80U, 0xffU}) {
                    CAPTURE(at);
                    file_bytes other(records.begin(), records.end());
                    other[at] ^= static_cast<std::byte>(turned);
                    if (reader.read(other).present != 0)
                        ++refused;
                    else
                        CHECK(reader.written() == other);
                }
            CHECK(refused > 0);
        }
    }

    TEST_CASE("a double that a float holds has one form") {
        const given_map given(hillside(), {0, 0}, false);
        const auto facts = given.facts();
        const auto file = nav::write_square(facts);
        const auto section = section_of(file);
        // Behind the trial, the blocks, the names and the three counts of the one block comes a bit for each point.
        std::size_t at = sizeof(khaoz_nav_drop_trial) + 2 + 1 + 2;
        for (const auto& [world, local] : facts.names[0].owners)
            at += 4 + world.size() + local.size();
        at += 6;
        const auto points = facts.blocks[0].bodies[0].descents.points.size();
        REQUIRE(section[at] == std::byte{0xff});
        // The first point is said to be a double and told as one.
        nav::byte_sink other;
        other.append(section.first(at));
        const auto flags = section.subspan(at, (points + 7) / 8);
        other.value(uint8_t{0xfe});
        other.append(flags.subspan(1));
        const auto add_planes = [&](auto number, std::size_t from) {
            for (std::size_t byte = 0; byte < sizeof(decltype(number(0))); ++byte)
                for (std::size_t i = from; i < (from == 0 ? 1 : points); ++i)
                    other.value(static_cast<uint8_t>(number(i) >> (8 * byte)));
        };
        const auto& rows = facts.blocks[0].bodies[0].descents.points;
        for (const auto axis : {&khaoz_nav_shape_point::x, &khaoz_nav_shape_point::y, &khaoz_nav_shape_point::z})
            add_planes([&](std::size_t i) { return std::bit_cast<uint32_t>(static_cast<float>(rows[i].*axis)); }, 1);
        for (const auto axis : {&khaoz_nav_shape_point::x, &khaoz_nav_shape_point::y, &khaoz_nav_shape_point::z})
            add_planes([&](std::size_t i) { return std::bit_cast<uint64_t>(rows[i].*axis); }, 0);
        const auto rest = section.subspan(at + flags.size() + 12 * points);
        other.append(rest);
        const auto refusal = read_refusal(with_section(file, other.data()), nav_test::expected_of(facts));
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_ORDER);
        CHECK(refusal.section == KHAOZ_NAV_PIECE_DESCENTS);
    }

    TEST_CASE("the writer reads nothing past the lists of a caller and refuses what two faces of a name say") {
        const given_map given(hillside(), {0, 0}, true);
        const auto& whole = *given.held.whole.bodies[0]->owner;
        const khaoz_nav_square_body body{whole.body, {}};
        const khaoz_nav_drop_trial trial{0.05F, 240, 4096};
        auto records = *given.records;
        auto rows = records.rows();
        khaoz_nav_square_desc desc{};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.maps = &given.held.token.value;
        desc.bodies = &body;
        desc.trials = &trial;
        desc.descents = &rows;
        desc.body_count = 1;
        desc.edge = {whole.columns.min_x, whole.columns.min_z, whole.columns.max_x, whole.columns.max_z};
        std::vector<uint8_t> file(1U << 20U);
        khaoz_nav_refusal refusal{};
        uint64_t needed = 0;
        const auto write = [&] { return khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal); };
        REQUIRE(write() == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        REQUIRE(needed > 0);

        const auto wrong = [&](auto change) {
            const auto before = records;
            change();
            rows = records.rows();
            CHECK(write() == KHAOZ_ERROR_INVALID_ARGUMENT);
            records = before;
            rows = records.rows();
        };
        wrong([&] { records.faces.pop_back(); });
        wrong([&] { records.points.pop_back(); });
        wrong([&] { records.fringe.pop_back(); });
        wrong([&] { records.owners.pop_back(); });
        wrong([&] { records.faces[0].point_count = 0xfffffffeU; });
        wrong([&] { records.faces[0].ground = 2; });
        wrong([&] { records.faces[0].reserved = 1; });
        wrong([&] { records.drops[0].way.width = 0; });
        wrong([&] { records.drops[0].way.height = -1; });
        wrong([&] { records.drops[0].way.width = 0x10000; });
        const auto wrong_rows = [&](auto change) {
            rows = records.rows();
            change();
            CHECK(write() == KHAOZ_ERROR_INVALID_ARGUMENT);
            rows = records.rows();
        };
        wrong_rows([&] { --rows.name_bytes; });
        wrong_rows([&] { rows.drifted = 2; });
        wrong_rows([&] { rows.reserved = 1; });
        wrong_rows([&] { rows.faces = nullptr; });
        // The answer over what the call reads.
        khaoz_nav_refusal kept{};
        static_assert(sizeof(khaoz_nav_refusal) <= sizeof(khaoz_nav_descents));
        union shared_rows {
            khaoz_nav_refusal refusal;
            khaoz_nav_descents rows;
        } shared{.rows = rows};
        desc.descents = &shared.rows;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &shared.refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(shared.rows.drops == rows.drops);
        desc.descents = nullptr;
        REQUIRE(write() == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_DESCENT);
        kept = refusal;
        CHECK(kept.x == 12);
        CHECK(kept.z == 4);
        desc.descents = &rows;

        // The drops from the columns 12 and 13 share the ground under their sources.
        const auto refuses = [&](uint32_t reason, auto change) {
            const auto before = records;
            change(records.faces[records.drops[1].first_face]);
            rows = records.rows();
            REQUIRE(write() == KHAOZ_OK);
            CHECK(refusal.reason == reason);
            CHECK(refusal.section == KHAOZ_NAV_PIECE_MAP);
            CHECK(refusal.x == 13);
            records = before;
            rows = records.rows();
        };
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, [](auto& face) { face.drift *= 2.0F; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, [](auto& face) { ++face.feature; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, [](auto& face) { face.installed_owner = face.owner; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, [&](auto& face) { records.points[face.first_point + 4].y += 1.0; });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, [](auto& face) { face.sets = KHAOZ_NAV_FACE_ON_WAY; });
    }

    TEST_CASE("a caller without room for the whole record learns how much it takes") {
        const given_map given(hillside(), {0, 0}, false);
        const nav_test::world_token world(nav_test::cut_and_read(given.held.whole));
        const read_record good(world.value(), {12, 4, 0}, {22, 2, 0});
        using capacity = uint32_t khaoz_nav_descent_rows::*;
        for (const capacity room : {&khaoz_nav_descent_rows::face_capacity, &khaoz_nav_descent_rows::point_capacity,
                                    &khaoz_nav_descent_rows::owner_capacity, &khaoz_nav_descent_rows::name_capacity,
                                    &khaoz_nav_descent_rows::fringe_capacity}) {
            auto rows = good.rows;
            auto faces = good.faces;
            rows.descent.faces = faces.data();
            faces[0].address = -77;
            --(rows.descent.*room);
            rows.descent.faces_needed = rows.descent.fringe_needed = 0;
            CHECK(khaoz_nav_world_read_drop(world.value(), &rows) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(rows.kind == KHAOZ_NAV_DROP_SLOPE);
            CHECK(rows.descent.faces_needed == good.rows.descent.faces_needed);
            CHECK(rows.descent.fringe_needed == good.rows.descent.fringe_needed);
            CHECK(faces[0].address == -77);
        }
        const auto refused = [&](auto change) {
            auto rows = good.rows;
            change(rows.descent);
            rows.kind = 9;
            CHECK(khaoz_nav_world_read_drop(world.value(), &rows) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(rows.kind == 9);
        };
        refused([](auto& record) { record.names = record.fringe; });
        refused([](auto& record) { record.owners = nullptr; });
        refused([](auto& record) { record.reserved = 1; });
    }
}
