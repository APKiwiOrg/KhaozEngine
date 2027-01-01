#include "nav_level_map.hpp"
#include "worlddata/nav/block_digest.hpp"
#include "worlddata/nav/block_walk.hpp"
#include "worlddata/nav/piece_refusal.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstring>
#include <functional>
#include <optional>
#include <string>

namespace {

namespace nav = nav_test::nav;
using file_bytes = std::vector<std::byte>;
constexpr std::size_t length_offset = nav::hash_offset - 4;

void seal(file_bytes& file) {
    if (file.size() >= nav::lengths_offset)
        std::ranges::copy(nav::square_hash(file), file.begin() + nav::hash_offset);
}

template <class T> T number(const file_bytes& file, std::size_t at) {
    T value;
    std::memcpy(&value, file.data() + at, sizeof(T));
    return value;
}
template <class T> void set(file_bytes& file, std::size_t at, T value) {
    std::memcpy(file.data() + at, &value, sizeof(T));
}

/// Two levels with stairs and drops, one of them over the border of the square, water and two bodies.
struct sample_file {
    nav_test::token walks, swims;
    nav::square_facts facts;
    file_bytes file;

    sample_file() {
        nav_test::level_map map(40, 12, 2);
        map.fill(0, 0.0F);
        for (int x = 6; x < 30; ++x)
            map.at({1, x, 5}) = 2.0F;
        // The ramp belongs to the upper level and has no ground under it.
        map.at({0, 3, 5}) = 1.25F;
        for (const int x : {4, 5}) {
            map.at({0, x, 5}) = nav_test::gap;
            map.at({1, x, 5}) = x == 4 ? 1.5F : 1.75F;
        }
        map.stair({0, 3, 5}, {1, 4, 5});
        map.link(KHAOZ_NAV_LINK_DROP, {1, 10, 5}, {0, 10, 7});
        map.link(KHAOZ_NAV_LINK_DROP, {1, 10, 5}, {0, 11, 7});
        map.link(KHAOZ_NAV_LINK_DROP, {1, 20, 5}, {0, 25, 7});
        map.links.back().terrain = 1;
        map.links.back().areas = 2;
        map.areas[{12, 2}] = 4;
        walks.value = map.create();
        const auto ground = map.capture(false);
        for (int z = 0; z < 3; ++z) {
            map.at({0, 1, z}) = 0.25F;
            map.replaced[{1, z}] = {{0.25F, 3.0F, 1}};
        }
        swims.value = map.create();
        const std::vector<khaoz_nav_water> water{{1, 0.5F, 1}, {41, 0.5F, 1}, {81, 0.5F, 1}};
        // The square ends between the columns 23 and 24 of the map, under the last drop.
        const nav_test::whole_map whole{{walks.hold(), swims.hold()}, ground.columns, water, {-280, 100}, {}};
        facts = whole.cut().square({-2, 0}, 7);
        file = nav::write_square(facts);
    }

    [[nodiscard]] std::size_t section(std::size_t index) const {
        std::size_t at = nav::lengths_offset + 4 * (nav::shared_sections + nav::body_sections * facts.bodies.size());
        for (std::size_t i = 0; i < index; ++i)
            at += number<uint32_t>(file, nav::lengths_offset + 4 * i);
        return at;
    }
    [[nodiscard]] static khaoz_nav_refusal read(const file_bytes& bytes, const nav::square_expected& expected) {
        try {
            static_cast<void>(nav::read_square(bytes, expected));
        } catch (const nav::piece_refused& refused) {
            return refused.detail;
        }
        return {};
    }
    [[nodiscard]] uint32_t reason(file_bytes bytes, bool sealed = true) const {
        if (sealed)
            seal(bytes);
        return read(bytes, nav_test::expected_of(facts)).reason;
    }
    /// The reason for facts that no map has, written as they are.
    [[nodiscard]] uint32_t reason_of(const std::function<void(nav::square_facts&)>& change) const {
        auto changed = facts;
        change(changed);
        return reason(nav::write_square(changed));
    }
};

struct new_note {
    std::size_t to;
    uint8_t rank;
};

/// Gives a stand of the first body a note for a direction that has none.
void add_note(nav::block_facts& block, nav::stand_place at, new_note note) {
    auto& own = block.bodies[0];
    nav::stand_at stand{};
    std::size_t found = 0;
    nav::for_stands(block.ground, own, [&](const nav::stand_at& row) {
        if (row.x == at.x && row.z == at.z && row.rank == at.rank) {
            stand = row;
            ++found;
        }
    });
    REQUIRE(found == 1);
    auto& noted = own.noted[stand.stand];
    REQUIRE((unsigned{noted} >> note.to & 1U) == 0);
    const auto before = std::popcount(unsigned{noted} & ((1U << note.to) - 1U));
    own.notes.insert(own.notes.begin() + stand.first_note + before, note.rank);
    noted = static_cast<uint8_t>(noted | 1U << note.to);
}

struct pile {
    std::size_t columns;
    uint8_t count;
};

/// Surfaces of both bodies in the last columns of the square, which are empty and far from everything else.
void pile_up(nav::square_facts& facts, pile added) {
    auto& block = facts.blocks.back();
    for (std::size_t column = nav::block_columns - added.columns; column < nav::block_columns; ++column) {
        block.ground.counts[column] = added.count;
        for (unsigned i = 0; i < added.count; ++i) {
            const auto height = static_cast<float>(i);
            block.ground.surfaces.push_back({height, 1.0F, 0});
            for (auto& body : block.bodies) {
                body.stands.push_back(1);
                body.steps.push_back(0);
                body.noted.push_back(0);
                body.resting.push_back(height);
            }
        }
    }
    facts.digests.back() = nav::block_digest(block, facts.place(nav::square_blocks - 1));
}

const sample_file& sample() {
    static const sample_file file;
    return file;
}

} // namespace

TEST_SUITE("nav_square_file") {

    TEST_CASE("a file for another place, body or rule and a damaged one say which they are") {
        const auto& good = sample();
        REQUIRE(good.reason(good.file, false) == KHAOZ_NAV_PIECE_REASON_NONE);
        const auto changed = [&](std::size_t at, uint32_t value) {
            auto file = good.file;
            set(file, at, value);
            return good.reason(file);
        };
        CHECK(changed(0, 0x424e454bU) == KHAOZ_NAV_PIECE_REASON_MAGIC);
        CHECK(changed(4, 0x01000002U) == KHAOZ_NAV_PIECE_REASON_VERSION);
        CHECK(changed(4, 0x00800001U) == KHAOZ_NAV_PIECE_REASON_VERSION);
        CHECK(changed(8, 0) == KHAOZ_NAV_PIECE_REASON_SQUARE);
        CHECK(changed(12, 1) == KHAOZ_NAV_PIECE_REASON_SQUARE);
        CHECK(changed(16, std::bit_cast<uint32_t>(0.5F)) == KHAOZ_NAV_PIECE_REASON_FRAME);
        CHECK(changed(20, std::bit_cast<uint32_t>(1.0F)) == KHAOZ_NAV_PIECE_REASON_FRAME);
        for (std::size_t side = 28; side < 44; side += 4) {
            CAPTURE(side);
            CHECK(changed(side, number<uint32_t>(good.file, side) ^ 1U) == KHAOZ_NAV_PIECE_REASON_FRAME);
        }
        CHECK(changed(44, 8) == KHAOZ_NAV_PIECE_REASON_RULES);
        CHECK(changed(48, 1) == KHAOZ_NAV_PIECE_REASON_BODY);
        CHECK(changed(length_offset, static_cast<uint32_t>(good.file.size() - 1)) == KHAOZ_NAV_PIECE_REASON_SIZE);
        auto other = good.file;
        set(other, good.section(3), 0.25);
        CHECK(good.reason(other) == KHAOZ_NAV_PIECE_REASON_BODY);

        // The same change without a new hash is damage, whatever it hits.
        other = good.file;
        set(other, 8, 0);
        CHECK(good.reason(other, false) == KHAOZ_NAV_PIECE_REASON_DAMAGED);
        for (std::size_t i = 0; i < 64; ++i) {
            other = good.file;
            const auto at = nav::hash_offset + i * (good.file.size() - nav::hash_offset) / 64;
            other[at] ^= std::byte{1} << (i % 8);
            CAPTURE(at);
            CHECK(good.reason(other, false) == KHAOZ_NAV_PIECE_REASON_DAMAGED);
        }

        auto low = good.facts;
        auto& numbers = low.bodies[1].numbers;
        numbers.height = std::nextafter(numbers.step, 0.0);
        const auto low_file = nav::write_square(low);
        const auto refused = sample_file::read(low_file, nav_test::expected_of(low));
        CHECK(refused.present == 1);
        CHECK(refused.reason == KHAOZ_NAV_PIECE_REASON_LOW_BODY);
        CHECK(refused.section == KHAOZ_NAV_PIECE_BODY);
        CHECK(refused.body == 1);
        CHECK(good.reason(low_file, false) == KHAOZ_NAV_PIECE_REASON_BODY);

        low.bodies[0].source[0] ^= 1U;
        const auto mismatch = sample_file::read(low_file, nav_test::expected_of(low));
        CHECK(mismatch.reason == KHAOZ_NAV_PIECE_REASON_BODY);
        CHECK(mismatch.body == 0);
    }

    TEST_CASE("a file cut short, made longer or with any length changed is refused under a right hash") {
        const auto& good = sample();
        const auto sections = nav::shared_sections + nav::body_sections * good.facts.bodies.size();
        for (std::size_t i = 0; i <= sections; ++i)
            for (const auto before : {std::size_t{0}, std::size_t{1}, std::size_t{5}}) {
                const auto at = i == sections ? good.file.size() : good.section(i);
                if (at - before == good.file.size())
                    continue;
                file_bytes file(good.file.begin(), good.file.begin() + static_cast<std::ptrdiff_t>(at - before));
                CAPTURE(i);
                CAPTURE(before);
                CHECK(good.reason(file) == KHAOZ_NAV_PIECE_REASON_SIZE);
                set(file, length_offset, static_cast<uint32_t>(file.size()));
                CHECK(good.reason(file) == KHAOZ_NAV_PIECE_REASON_LENGTH);
            }
        for (std::size_t size = 0; size < nav::lengths_offset; size += 7)
            CHECK(good.reason(file_bytes(good.file.begin(), good.file.begin() + static_cast<std::ptrdiff_t>(size)),
                              false) == KHAOZ_NAV_PIECE_REASON_SIZE);
        CHECK(good.reason(file_bytes(nav::square_bytes_limit + 1), false) == KHAOZ_NAV_PIECE_REASON_SIZE);
        auto longer = good.file;
        longer.push_back({});
        set(longer, length_offset, static_cast<uint32_t>(longer.size()));
        CHECK(good.reason(longer) == KHAOZ_NAV_PIECE_REASON_LENGTH);

        for (std::size_t i = 0; i < sections; ++i) {
            const auto at = nav::lengths_offset + 4 * i;
            const auto length = number<uint32_t>(good.file, at);
            for (const uint32_t value : {length + 1, length - 1, 0U, ~0U}) {
                if (value == length)
                    continue;
                auto file = good.file;
                set(file, at, value);
                CAPTURE(i);
                CHECK(good.reason(file) == KHAOZ_NAV_PIECE_REASON_LENGTH);
                // One byte moves from the next section to this one, so only their contents can tell.
                if (value != length + 1 || i + 1 == sections || number<uint32_t>(good.file, at + 4) == 0)
                    continue;
                set(file, at + 4, number<uint32_t>(good.file, at + 4) - 1);
                CHECK(good.reason(file) != KHAOZ_NAV_PIECE_REASON_NONE);
            }
        }
    }

    TEST_CASE("no turned bit under a right hash gives facts that write another file") {
        const auto& good = sample();
        const auto from = good.section(0);
        std::size_t refused = 0;
        for (std::size_t i = 0; i < 96; ++i) {
            auto file = good.file;
            const auto at = from + i * (file.size() - from) / 96;
            file[at] ^= std::byte{1} << (i % 8);
            seal(file);
            CAPTURE(at);
            std::optional<nav::square_facts> facts;
            try {
                facts = nav::read_square(file, nav_test::expected_of(good.facts));
            } catch (const nav::piece_refused&) {
                ++refused;
            }
            if (facts)
                CHECK(nav::write_square(*facts) == file);
        }
        CHECK(refused > 0);
    }

    TEST_CASE("each count, order, reach and price that breaks a rule is refused for it") {
        const auto& good = sample();
        using reason_code = khaoz_nav_piece_reason;
        const auto refuses = [&](reason_code reason, const char* what, auto change) {
            INFO(std::string(what));
            CHECK(good.reason_of(change) == static_cast<uint32_t>(reason));
        };
        // The block that holds the stairs and the drops, and the body that walks.
        const auto linked =
            std::ranges::find_if(good.facts.blocks, [](const auto& block) { return !block.bodies[0].links.empty(); });
        REQUIRE(linked != good.facts.blocks.end());
        const auto busy = static_cast<std::size_t>(linked - good.facts.blocks.begin());
        const auto body = [busy](nav::square_facts& facts) -> nav::body_facts& { return facts.blocks[busy].bodies[0]; };
        const auto ground = [busy](nav::square_facts& facts) -> nav::column_facts& {
            return facts.blocks[busy].ground;
        };
        const auto link = [body](nav::square_facts& facts, uint8_t kind) -> nav::link_facts& {
            return *std::ranges::find(body(facts).links, kind, &nav::link_facts::kind);
        };

        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a height that is not finite",
                [&](auto& facts) { ground(facts).surfaces[3].height = std::numeric_limits<float>::infinity(); });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a negative headroom",
                [&](auto& facts) { ground(facts).surfaces[3].headroom = -1.0F; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, "a column that descends", [&](auto& facts) {
            auto& columns = ground(facts);
            const auto two = std::ranges::find(columns.counts, uint8_t{2});
            std::size_t first = 0;
            for (auto count = columns.counts.begin(); count != two; ++count)
                first += *count;
            std::swap(columns.surfaces[first].height, columns.surfaces[first + 1].height);
        });
        refuses(KHAOZ_NAV_PIECE_REASON_DIGEST, "a digest that is not the one of its block",
                [&](auto& facts) { facts.digests[3][0] ^= std::byte{1}; });
        refuses(KHAOZ_NAV_PIECE_REASON_DIGEST, "a height that is not the one of its digest",
                [&](auto& facts) { ground(facts).surfaces.back().height += 0.01F; });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "no relied block at all", [](auto& facts) { facts.relied.clear(); });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "a relied block left out",
                [](auto& facts) { facts.relied.erase(facts.relied.begin() + 7); });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "a relied block that nothing was read from", [](auto& facts) {
            auto far = facts.relied.back();
            far.place.x += 9;
            facts.relied.push_back(far);
        });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "relied blocks out of order",
                [](auto& facts) { std::swap(facts.relied[0], facts.relied[1]); });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "a relied block named twice",
                [](auto& facts) { facts.relied[1] = facts.relied[0]; });
        refuses(KHAOZ_NAV_PIECE_REASON_RELIED, "a relied block of the square itself",
                [](auto& facts) { facts.relied.front().place = facts.place(0); });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a height at rest that is not finite",
                [&](auto& facts) { body(facts).resting[0] = std::numeric_limits<float>::quiet_NaN(); });
        refuses(KHAOZ_NAV_PIECE_REASON_REACH, "a step to a column where nobody stands", [&](auto& facts) {
            // The first stand of the map has nothing to its west.
            body(facts).steps[0] |= uint8_t{2};
        });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, "a note that says what holds without it", [&](auto& facts) {
            auto& own = body(facts);
            const auto free = static_cast<std::size_t>(std::ranges::find(own.noted, uint8_t{0}) - own.noted.begin());
            std::size_t before = 0;
            for (std::size_t i = 0; i < free; ++i)
                before += static_cast<std::size_t>(std::popcount(own.noted[i]));
            own.noted[free] = 1;
            own.notes.insert(own.notes.begin() + static_cast<std::ptrdiff_t>(before), 0);
        });
        refuses(KHAOZ_NAV_PIECE_REASON_REACH, "a note for a rank that is not there",
                [&](auto& facts) { *std::ranges::find(body(facts).notes, uint8_t{1}) = 9; });
        refuses(KHAOZ_NAV_PIECE_REASON_LAYER, "a note that its neighbour does not share", [&](auto& facts) {
            // The ground beside the bridge claims the layer of the bridge.
            add_note(facts.blocks[busy], {50, 40, 0}, {2, 1});
        });
        refuses(KHAOZ_NAV_PIECE_REASON_LAYER, "a note between two columns with nothing around them", [](auto& facts) {
            pile_up(facts, {2, 2});
            add_note(facts.blocks.back(), {62, 63, 0}, {0, 1});
        });
        refuses(KHAOZ_NAV_PIECE_REASON_LAYER, "notes that agree in pairs and not around a corner", [&](auto& facts) {
            // Two columns of the bridge swap their layers, and the ground beside them goes on from both.
            for (const auto rank : {uint8_t{0}, uint8_t{1}}) {
                const auto other = static_cast<uint8_t>(1 - rank);
                add_note(facts.blocks[busy], {50, 41, rank}, {0, other});
                add_note(facts.blocks[busy], {51, 41, rank}, {1, other});
            }
        });
        CHECK(good.reason_of([](auto& facts) { pile_up(facts, {1, 254}); }) == KHAOZ_NAV_PIECE_REASON_NONE);
        refuses(KHAOZ_NAV_PIECE_REASON_COUNT, "a stand without a rank left for it",
                [](auto& facts) { pile_up(facts, {1, 255}); });
        // The columns that the second body has instead of the captured ones, now said to carry ranks alone.
        const auto ranks_only = [&](nav::square_facts& facts, const khaoz_nav_surface& surface, bool closed) {
            for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
                auto& block = facts.blocks[i];
                auto& own = block.bodies[1];
                if (own.own == nav::own_columns::none)
                    continue;
                own.own = nav::own_columns::stands;
                const auto changed = std::ranges::find(own.columns.surfaces, 0.25F, &khaoz_nav_surface::height);
                REQUIRE(changed != own.columns.surfaces.end());
                for (auto at = changed; at != own.columns.surfaces.end(); ++at)
                    if (at->height == 0.25F)
                        *at = surface;
                if (closed) {
                    // One more surface above the first of them, which nobody stands on.
                    const auto at = changed - own.columns.surfaces.begin();
                    std::size_t column = 0;
                    for (std::ptrdiff_t left = at; left >= own.columns.counts[column]; ++column)
                        left -= own.columns.counts[column];
                    ++own.columns.counts[column];
                    own.columns.surfaces.insert(own.columns.surfaces.begin() + at + 1, {9.0F, surface.headroom, 0});
                    own.stands.insert(own.stands.begin() + at + 1, 0);
                }
                facts.digests[i] = nav::block_digest(block, facts.place(i));
            }
        };
        constexpr float open = std::numeric_limits<float>::infinity();
        CHECK(good.reason_of([&](auto& facts) { ranks_only(facts, {0.25F, open, 0}, false); }) ==
              KHAOZ_NAV_PIECE_REASON_NONE);
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a rank under a ceiling",
                [&](auto& facts) { ranks_only(facts, {0.25F, 3.0F, 0}, false); });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a rank in an area",
                [&](auto& facts) { ranks_only(facts, {0.25F, open, 1}, false); });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a rank that nobody stands on",
                [&](auto& facts) { ranks_only(facts, {0.25F, open, 0}, true); });
        refuses(KHAOZ_NAV_PIECE_REASON_REACH, "a stair beyond the next column",
                [&](auto& facts) { link(facts, KHAOZ_NAV_LINK_STAIR).dx *= 2; });
        refuses(KHAOZ_NAV_PIECE_REASON_REACH, "a drop beyond the reach of the format",
                [&](auto& facts) { link(facts, KHAOZ_NAV_LINK_DROP).dx = nav::farthest_landing + 1; });
        refuses(KHAOZ_NAV_PIECE_REASON_REACH, "a drop to a rank that is not there",
                [&](auto& facts) { link(facts, KHAOZ_NAV_LINK_DROP).rank = 5; });
        refuses(KHAOZ_NAV_PIECE_REASON_VALUE, "a link of no kind",
                [&](auto& facts) { link(facts, KHAOZ_NAV_LINK_DROP).kind = 3; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, "two drops in the wrong order", [&](auto& facts) {
            auto& first = link(facts, KHAOZ_NAV_LINK_DROP);
            std::swap(first, *(&first + 1));
        });
        refuses(KHAOZ_NAV_PIECE_REASON_PRICE, "a drop below its distance", [&](auto& facts) {
            auto& drop = link(facts, KHAOZ_NAV_LINK_DROP);
            drop.price = static_cast<float>(std::abs(drop.dz)) * 0.25F - 0.01F;
        });
        refuses(KHAOZ_NAV_PIECE_REASON_PRICE, "a price that is not a number", [&](auto& facts) {
            link(facts, KHAOZ_NAV_LINK_STAIR).price = std::numeric_limits<float>::quiet_NaN();
        });
        refuses(KHAOZ_NAV_PIECE_REASON_PRICE, "a drop that ends above its start", [&](auto& facts) {
            for (auto& own : facts.blocks)
                for (auto& row : own.bodies[0].links)
                    if (row.landing == 0.0F && row.terrain)
                        row.landing = 8.0F;
        });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, "a refused step that nobody can take",
                [&](auto& facts) { body(facts).refusals.back().steps[0] |= uint8_t{2}; });
        refuses(KHAOZ_NAV_PIECE_REASON_ORDER, "a refusal that every view has already", [&](auto& facts) {
            auto& planes = body(facts).refusals;
            REQUIRE(planes.back().view == nav::every_view);
            const auto at = std::ranges::find(planes.back().cells, uint8_t{1}) - planes.back().cells.begin();
            planes.front().cells[static_cast<std::size_t>(at)] = 1;
        });
        const auto trial = [&](auto number, auto value) {
            CAPTURE(value);
            auto changed = good.facts;
            changed.trials[1].*number = value;
            auto bytes = nav::write_square(changed);
            const auto refusal = sample_file::read(bytes, nav_test::expected_of(good.facts));
            CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_VALUE);
            CHECK(refusal.section == KHAOZ_NAV_PIECE_DESCENTS);
            CHECK(refusal.body == 1);
        };
        for (const float seconds : {0.0F, -0.05F, 0x1p31F, open, nav_test::gap})
            trial(&khaoz_nav_drop_trial::slice_seconds, seconds);
        for (const uint32_t count : {0U, 0x80000000U}) {
            trial(&khaoz_nav_drop_trial::slices, count);
            trial(&khaoz_nav_drop_trial::live_faces, count);
        }
        // The largest float below 2^31.
        CHECK(good.reason_of([](auto& facts) { facts.trials[1] = {0x1.fffffep30F, 0x7fffffffU, 0x7fffffffU}; }) ==
              KHAOZ_NAV_PIECE_REASON_NONE);
        refuses(KHAOZ_NAV_PIECE_REASON_LENGTH, "own columns that are named and not there", [&](auto& facts) {
            for (auto& block : facts.blocks)
                if (auto& own = block.bodies[1]; own.own != nav::own_columns::none)
                    own.columns = block.ground;
        });
    }
    TEST_CASE("a file beyond its limit is refused as it is written") {
        auto facts = sample().facts;
        facts.blocks[0].water.resize(nav::square_bytes_limit / 8);
        uint32_t reason = KHAOZ_NAV_PIECE_REASON_NONE;
        try {
            static_cast<void>(nav::write_square(facts));
        } catch (const nav::piece_refused& refused) {
            reason = refused.detail.reason;
            CHECK(refused.detail.x == -512);
        }
        CHECK(reason == KHAOZ_NAV_PIECE_REASON_COUNT);
    }

    TEST_CASE("the calls tell a wrong call from a refused map or file and give a block's facts back") {
        const auto& good = sample();
        nav_test::level_map map(6, 4);
        map.fill(0, 1.0F);
        map.body_height = 0.5;
        map.areas[{2, 2}] = 4;
        nav_test::token token;
        token.value = map.create();
        khaoz_nav_square_body body{token.hold()->owner->body, {}};
        body.source[5] = 3;
        khaoz_nav_square_desc desc{};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.maps = &token.value;
        desc.bodies = &body;
        khaoz_nav_drop_trial trial{0.05F, 240, 4096};
        desc.trials = &trial;
        desc.body_count = 1;
        desc.first_x = 62;
        desc.edge = {0.0F, 0.0F, 6.0F * map.cell, 4.0F * map.cell};
        khaoz_nav_refusal refusal{};
        uint64_t needed = 0;
        REQUIRE(khaoz_nav_square_write(&desc, nullptr, 0, &needed, &refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<uint8_t> file(needed);
        REQUIRE(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) == KHAOZ_OK);
        CHECK(needed == file.size());
        CHECK(refusal.present == 0);

        nav_test::token low_map;
        map.body_height = std::nextafter(body.numbers.step, 0.0);
        low_map.value = map.create();
        const khaoz_nav_square_body low_body{low_map.hold()->owner->body, {}};
        auto low_desc = desc;
        low_desc.maps = &low_map.value;
        low_desc.bodies = &low_body;
        CHECK(khaoz_nav_square_write(&low_desc, nullptr, 0, &needed, &refusal) == KHAOZ_OK);
        CHECK(refusal.present == 1);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_LOW_BODY);
        CHECK(refusal.section == KHAOZ_NAV_PIECE_MAP);
        CHECK(refusal.body == 0);
        CHECK(needed == 0);

        body.numbers.radius += 0.125;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_BODY);
        CHECK(needed == 0);
        body.numbers.radius -= 0.125;
        trial.slices = 0;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_VALUE);
        CHECK(refusal.section == KHAOZ_NAV_PIECE_MAP);
        CHECK(needed == 0);
        trial.slices = 240;
        desc.trials = nullptr;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        desc.trials = &trial;
        desc.edge.max_z += map.cell;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
        desc.edge.max_z = desc.edge.min_z;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        desc.edge.max_z = 4.0F * map.cell;

        // An output over what the call reads is refused before anything is written there.
        const auto held = token.value;
        const auto refused_apart = [&](uint64_t* count, khaoz_nav_refusal* where) {
            CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), count, where) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
        };
        refused_apart(&token.value, &refusal);
        CHECK(token.value == held);
        const auto rows_of = map.capture(true);
        union shared_rows {
            khaoz_nav_refusal refusal;
            khaoz_nav_water water;
            khaoz_nav_square_body body;
            khaoz_nav_drop_trial trial;
            khaoz_nav_surface surfaces[24];
            shared_rows() : surfaces{} {}
        } shared;
        std::ranges::copy(rows_of.surfaces, shared.surfaces);
        desc.ground = rows_of.columns;
        desc.ground.surfaces = shared.surfaces;
        refused_apart(&needed, &shared.refusal);
        CHECK(shared.surfaces[0].height == 1.0F);
        desc.ground.min_x = std::numeric_limits<float>::quiet_NaN();
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_FRAME);
        desc.ground = {};
        shared.water = {0, 2.0F, 0};
        desc.water = &shared.water;
        desc.water_count = 1;
        refused_apart(&needed, &shared.refusal);
        CHECK(shared.water.height == 2.0F);
        desc.water_count = 0;
        shared.trial = trial;
        desc.trials = &shared.trial;
        refused_apart(&needed, &shared.refusal);
        CHECK(shared.trial.slices == trial.slices);
        desc.trials = &trial;
        shared.body = body;
        desc.bodies = &shared.body;
        refused_apart(&needed, &shared.refusal);
        CHECK(shared.body.numbers.radius == body.numbers.radius);
        desc.bodies = &body;
        desc.square_x = nav::farthest_square;
        CHECK(khaoz_nav_square_write(&desc, file.data(), file.size(), &needed, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);

        khaoz_nav_square_expected expected{};
        expected.byte_size = sizeof(expected);
        expected.abi_version = khaoz_native_abi_version();
        expected.bodies = &body;
        expected.body_count = 1;
        expected.cell_size = map.cell;
        expected.origin_x = -62.0F * map.cell;
        expected.edge = desc.edge;
        khaoz_worldstore_token blocks = 1;
        CHECK(khaoz_nav_square_read(file.data(), file.size(), &expected, 0, &blocks, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        expected.bodies = &shared.body;
        CHECK(khaoz_nav_square_read(file.data(), file.size(), &expected, 2, &blocks, &shared.refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(shared.body.numbers.radius == body.numbers.radius);
        expected.bodies = &body;
        std::vector<uint8_t> other(good.file.size());
        std::ranges::transform(good.file, other.begin(), [](std::byte byte) { return std::to_integer<uint8_t>(byte); });
        CHECK(khaoz_nav_square_read(other.data(), other.size(), &expected, 3, &blocks, &refusal) == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_NAV_PIECE_REASON_SQUARE);
        CHECK(blocks == 0);
        REQUIRE(khaoz_nav_square_read(file.data(), file.size(), &expected, 2, &blocks, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);

        khaoz_nav_block_rows rows{};
        rows.byte_size = sizeof(rows);
        rows.abi_version = khaoz_native_abi_version();
        // Only the second block was chosen, and it holds the columns from the third one on.
        CHECK(khaoz_nav_blocks_facts(blocks, 0, 0, 4, &rows) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_nav_blocks_facts(token.value, 1, 0, 4, &rows) == KHAOZ_ERROR_WRONG_KIND);
        REQUIRE(khaoz_nav_blocks_facts(blocks, 1, 0, 4, &rows) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(rows.surfaces_needed == 16);
        std::vector<khaoz_nav_block_surface> surfaces(rows.surfaces_needed);
        rows.surfaces = surfaces.data();
        rows.surface_capacity = rows.surfaces_needed;
        REQUIRE(khaoz_nav_blocks_facts(blocks, 1, 0, 4, &rows) == KHAOZ_OK);
        const auto& marked = surfaces[8];
        CHECK(marked.x == 64);
        CHECK(marked.z == 2);
        CHECK(marked.areas == 4);
        CHECK(marked.refused == 1);
        CHECK(marked.steps == 0xff);
        CHECK(marked.same_layer[0] == 0);
        CHECK(khaoz_nav_blocks_release(blocks) == KHAOZ_OK);
        CHECK(khaoz_nav_blocks_release(blocks) == KHAOZ_ERROR_STALE_HANDLE);
    }
}
