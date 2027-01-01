#include "block_walk.hpp"
#include "height_forecast.hpp"
#include "piece_refusal.hpp"
#include "square_file.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

/// Reads one section and never past its end. What a count needs is there before any memory is taken for it.
class byte_source {
  public:
    byte_source(std::span<const std::byte> bytes, piece_position at) noexcept : bytes_(bytes), at_(at) {}

    [[nodiscard]] std::span<const std::byte> take(std::size_t size) {
        if (size > bytes_.size())
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto taken = bytes_.first(size);
        bytes_ = bytes_.subspan(size);
        return taken;
    }
    template <class T> [[nodiscard]] T value() {
        T result;
        std::memcpy(&result, take(sizeof(T)).data(), sizeof(T));
        return result;
    }
    template <class T> [[nodiscard]] std::vector<T> rows(std::size_t count) {
        if (count > bytes_.size() / sizeof(T))
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto from = take(count * sizeof(T));
        std::vector<T> result(count);
        if (count != 0)
            std::memcpy(result.data(), from.data(), from.size());
        return result;
    }
    [[nodiscard]] std::vector<uint8_t> bytes(std::size_t count) { return rows<uint8_t>(count); }
    template <class T> [[nodiscard]] std::vector<T> planes(std::size_t count) {
        if (count > bytes_.size() / sizeof(T))
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
        const auto from = take(count * sizeof(T));
        std::vector<T> result(count);
        for (std::size_t i = 0; i < count; ++i) {
            uint32_t bits = 0;
            for (std::size_t byte = 0; byte < sizeof(T); ++byte)
                bits |= std::to_integer<uint32_t>(from[byte * count + i]) << (8 * byte);
            result[i] = static_cast<T>(bits);
        }
        return result;
    }
    [[nodiscard]] std::vector<uint8_t> bits(std::size_t count) {
        const auto from = take((count + 7) / 8);
        std::vector<uint8_t> result(count);
        for (std::size_t i = 0; i < count; ++i)
            result[i] = std::to_integer<uint8_t>(from[i / 8] >> (i % 8) & std::byte{1});
        if (count % 8 != 0 && std::to_integer<unsigned>(from.back()) >> (count % 8) != 0)
            refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        return result;
    }
    void end() const {
        if (!bytes_.empty())
            refuse(KHAOZ_NAV_PIECE_REASON_LENGTH);
    }
    [[noreturn]] void refuse(uint32_t reason) const { refuse_piece(reason, at_); }

  private:
    std::span<const std::byte> bytes_;
    piece_position at_;
};

piece_position column_at(const square_facts& facts, std::size_t column, piece_position at) noexcept {
    const auto place = facts.place(column / block_columns);
    at.x = place.x * block_side + static_cast<int32_t>(column % block_side);
    at.z = place.z * block_side + static_cast<int32_t>(column % block_columns / block_side);
    return at;
}

/// Counts and surfaces of a list of columns, checked column by column.
class surface_rows {
  public:
    surface_rows(byte_source& input, std::size_t columns) : counts_(input.bytes(columns)) {
        std::size_t total = 0;
        for (const auto count : counts_)
            total += count;
        if (total > square_surfaces_limit)
            input.refuse(KHAOZ_NAV_PIECE_REASON_COUNT);
        heights_ = input.planes<uint32_t>(total);
        headroom_ = input.planes<uint32_t>(total);
        areas_ = input.planes<uint32_t>(total);
    }

    void next_column(column_facts& facts, const piece_position& at) {
        const auto column = facts.counts.size();
        const unsigned count = counts_[column_++];
        facts.counts.push_back(static_cast<uint8_t>(count));
        float below = -std::numeric_limits<float>::infinity();
        for (unsigned i = 0; i < count; ++i, ++surface_) {
            const auto bits = unfolded(heights_[surface_]) + forecast_.next({column, i});
            forecast_.saw({column, i}, bits);
            const khaoz_nav_surface surface{std::bit_cast<float>(bits), std::bit_cast<float>(headroom_[surface_]),
                                            areas_[surface_]};
            if (!std::isfinite(surface.height) || !(surface.headroom >= 0.0F))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, at);
            if (!(surface.height > below))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, at);
            below = surface.height;
            facts.surfaces.push_back(surface);
        }
    }

  private:
    std::vector<uint8_t> counts_;
    std::vector<uint32_t> heights_, headroom_, areas_;
    std::size_t column_{}, surface_{};
    height_forecast forecast_;
};

void read_blocks(byte_source input, square_facts& facts) {
    for (auto& digest : facts.digests)
        digest = input.value<digest256>();
    const auto count = input.value<uint32_t>();
    const auto places = input.rows<block_place>(count);
    for (const auto place : places)
        facts.relied.push_back({place, {}});
    for (auto& block : facts.relied)
        block.digest = input.value<digest256>();
    input.end();
}

void read_ground(byte_source input, square_facts& facts, const piece_position& at) {
    surface_rows rows(input, square_blocks * block_columns);
    const auto wet = input.bits(square_blocks * block_columns);
    const auto count = static_cast<std::size_t>(std::ranges::count(wet, uint8_t{1}));
    const auto levels = input.planes<uint32_t>(count);
    const auto areas = input.planes<uint32_t>(count);
    input.end();
    std::size_t next = 0;
    uint32_t level = 0;
    facts.blocks.resize(square_blocks);
    for (std::size_t column = 0; column < wet.size(); ++column) {
        auto& block = facts.blocks[column / block_columns];
        const auto here = column_at(facts, column, at);
        rows.next_column(block.ground, here);
        if (wet[column] == 0)
            continue;
        level += unfolded(levels[next]);
        const float height = std::bit_cast<float>(level);
        if (!std::isfinite(height))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, here);
        block.water.push_back({static_cast<uint16_t>(column % block_columns), height, areas[next++]});
    }
}

/// Returns whether each column of the square is the body's own one.
std::vector<uint8_t> read_own(byte_source input, square_facts& facts, std::size_t body, const piece_position& at) {
    const auto owns = [&](const block_facts& block) { return block.bodies[body].own != own_columns::none; };
    if (std::ranges::none_of(facts.blocks, owns)) {
        input.end();
        return std::vector<uint8_t>(square_blocks * block_columns);
    }
    auto changed = input.bits(square_blocks * block_columns);
    surface_rows rows(input, static_cast<std::size_t>(std::ranges::count(changed, uint8_t{1})));
    input.end();
    std::size_t total = 0;
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        auto& block = facts.blocks[i];
        auto& own = block.bodies[body];
        const auto flags = std::span(changed).subspan(i * block_columns, block_columns);
        // A block has own columns when at least one differs, and no other block names one.
        if (owns(block) != (std::ranges::find(flags, uint8_t{1}) != flags.end()))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, column_at(facts, i * block_columns, at));
        if (!owns(block))
            continue;
        std::size_t first = 0;
        for (std::size_t column = 0; column < block_columns; ++column) {
            const auto here = column_at(facts, i * block_columns + column, at);
            const auto captured = std::span(block.ground.surfaces).subspan(first, block.ground.counts[column]);
            first += captured.size();
            if (flags[column] == 0) {
                own.columns.counts.push_back(static_cast<uint8_t>(captured.size()));
                own.columns.surfaces.insert(own.columns.surfaces.end(), captured.begin(), captured.end());
                continue;
            }
            const auto begin = own.columns.surfaces.size();
            rows.next_column(own.columns, here);
            if (same_columns(std::span(own.columns.surfaces).subspan(begin), captured))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, here);
        }
        total += own.columns.surfaces.size();
    }
    if (total > square_surfaces_limit)
        input.refuse(KHAOZ_NAV_PIECE_REASON_COUNT);
    return changed;
}

/// Each stand of a column needs a rank. An own column that only carries ranks has nothing but them.
void check_stands(const square_facts& facts, std::size_t body, const std::vector<uint8_t>& changed,
                  const piece_position& at) {
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& own = facts.blocks[i].bodies[body];
        const auto& columns = facts.blocks[i].columns(body);
        std::size_t first = 0;
        for (std::size_t column = 0; column < block_columns; ++column) {
            const std::size_t count = columns.counts[column];
            const auto stands = std::span(own.stands).subspan(first, count);
            const auto surfaces = std::span(columns.surfaces).subspan(first, count);
            first += count;
            const bool full = count >= no_rank && std::ranges::find(stands, uint8_t{0}) == stands.end();
            if (full)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, column_at(facts, i * block_columns + column, at));
            if (own.own != own_columns::stands || changed[i * block_columns + column] == 0)
                continue;
            const auto bare = [](const khaoz_nav_surface& surface) {
                return surface.areas == 0 && surface.headroom == std::numeric_limits<float>::infinity();
            };
            if (std::ranges::find(stands, uint8_t{0}) != stands.end() || !std::ranges::all_of(surfaces, bare))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, column_at(facts, i * block_columns + column, at));
        }
    }
}

/// Cuts a list over all stands or links of the square into those of its blocks.
template <class T> class block_cutter {
  public:
    explicit block_cutter(std::vector<T> values) : values_(std::move(values)) {}
    [[nodiscard]] std::vector<T> next(std::size_t count) {
        const auto from = std::span(values_).subspan(first_, count);
        first_ += count;
        return {from.begin(), from.end()};
    }

  private:
    std::vector<T> values_;
    std::size_t first_{};
};

void read_identity(byte_source& input, square_facts& facts, const body_identity& expected) {
    khaoz_nav_body numbers{};
    numbers.radius = input.value<double>();
    numbers.height = input.value<double>();
    numbers.surface_reach = input.value<double>();
    numbers.step = input.value<double>();
    numbers.required_areas = input.value<uint32_t>();
    numbers.excluded_areas = input.value<uint32_t>();
    const auto checks = input.value<uint32_t>();
    if (checks > 1)
        input.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    numbers.checks_headroom = static_cast<uint8_t>(checks);
    const auto source = input.value<std::array<uint8_t, 32>>();
    if (!same_numbers(numbers, expected.numbers) || source != expected.source)
        input.refuse(KHAOZ_NAV_PIECE_REASON_BODY);
    if (low_piece_body(numbers))
        input.refuse(KHAOZ_NAV_PIECE_REASON_LOW_BODY);
    facts.bodies.push_back({numbers, source});
}

void read_links(byte_source& input, square_facts& facts, std::size_t body, const std::vector<uint8_t>& counts) {
    std::size_t total = 0;
    for (const auto count : counts)
        total += count;
    const auto kinds = input.bytes(total);
    const auto along_x = input.planes<int16_t>(total);
    const auto along_z = input.planes<int16_t>(total);
    const auto ranks = input.bytes(total);
    const auto prices = input.planes<uint32_t>(total);
    const auto over_ground = [](uint8_t kind) { return (kind & link_terrain_bit) != 0; };
    const auto areas = input.planes<uint32_t>(static_cast<std::size_t>(std::ranges::count_if(kinds, over_ground)));
    std::size_t link = 0;
    std::size_t area = 0;
    std::size_t stand = 0;
    std::vector<link_facts*> outward;
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& block = facts.blocks[i];
        auto& own = facts.blocks[i].bodies[body];
        for (uint32_t here = 0; here < own.steps.size(); ++here, ++stand)
            for (unsigned next = 0; next < counts[stand]; ++next, ++link) {
                const bool terrain = over_ground(kinds[link]);
                own.links.push_back({here, along_x[link], along_z[link], 0.0F, std::bit_cast<float>(prices[link]),
                                     terrain ? areas[area++] : 0,
                                     static_cast<uint8_t>(kinds[link] & ~unsigned{link_terrain_bit}), ranks[link],
                                     terrain});
            }
        const auto place = facts.place(i);
        for_links(block.columns(body), own, [&](const stand_at& at, const link_facts& from) {
            if (!same_square(place, block_at(place, at.x + from.dx, at.z + from.dz)))
                outward.push_back(&own.links[static_cast<std::size_t>(&from - own.links.data())]);
        });
    }
    const auto landings = input.planes<uint32_t>(outward.size());
    for (std::size_t i = 0; i < outward.size(); ++i)
        outward[i]->landing = std::bit_cast<float>(landings[i]);
}

void read_refusals(byte_source& input, square_facts& facts, std::size_t body) {
    std::size_t stands = 0;
    std::size_t links = 0;
    for (const auto& block : facts.blocks) {
        stands += block.bodies[body].steps.size();
        links += block.bodies[body].links.size();
    }
    const unsigned views = input.value<uint8_t>();
    int last = -1;
    for (unsigned i = 0; i < views; ++i) {
        const auto view = input.value<uint8_t>();
        if (view > every_view || view <= last)
            input.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        last = view;
        block_cutter cells(input.bits(stands));
        block_cutter steps(input.bytes(stands));
        block_cutter denied(input.bits(links));
        bool any = false;
        for (auto& block : facts.blocks) {
            auto& own = block.bodies[body];
            refusal_facts plane{view, cells.next(own.steps.size()), steps.next(own.steps.size()),
                                denied.next(own.links.size())};
            const auto set = [](uint8_t value) { return value != 0; };
            if (std::ranges::none_of(plane.cells, set) && std::ranges::none_of(plane.steps, set) &&
                std::ranges::none_of(plane.links, set))
                continue;
            any = true;
            own.refusals.push_back(std::move(plane));
        }
        if (!any)
            input.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
    }
}

struct body_sources {
    byte_source body, own_columns;
};

void read_body(body_sources sources, square_facts& facts, const body_identity& expected, piece_position at) {
    auto& input = sources.body;
    const auto body = facts.bodies.size();
    read_identity(input, facts, expected);
    for (auto& block : facts.blocks) {
        const auto own = input.value<uint8_t>();
        if (own > static_cast<uint8_t>(own_columns::stands))
            input.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
        block.bodies.emplace_back().own = static_cast<own_columns>(own);
    }
    at.section = KHAOZ_NAV_PIECE_OWN_COLUMNS;
    const auto changed = read_own(sources.own_columns, facts, body, at);

    std::size_t surfaces = 0;
    for (const auto& block : facts.blocks)
        surfaces += block.columns(body).surfaces.size();
    block_cutter stands(input.bits(surfaces));
    std::size_t total = 0;
    for (auto& block : facts.blocks) {
        auto& own = block.bodies[body];
        own.stands = stands.next(block.columns(body).surfaces.size());
        const auto count = static_cast<std::size_t>(std::ranges::count(own.stands, uint8_t{1}));
        own.steps.resize(count);
        total += count;
    }
    check_stands(facts, body, changed, at);
    block_cutter steps(input.bytes(total));
    block_cutter noted(input.bytes(total));
    std::vector<std::size_t> notes;
    std::size_t all_notes = 0;
    for (auto& block : facts.blocks) {
        auto& own = block.bodies[body];
        own.steps = steps.next(own.steps.size());
        own.noted = noted.next(own.steps.size());
        auto& count = notes.emplace_back();
        for (const auto ways : own.noted)
            count += static_cast<std::size_t>(std::popcount(ways));
        all_notes += count;
    }
    block_cutter ranks(input.bytes(all_notes));
    block_cutter resting(input.planes<uint32_t>(total));
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        auto& block = facts.blocks[i];
        auto& own = block.bodies[body];
        own.notes = ranks.next(notes[i]);
        const auto differences = resting.next(own.steps.size());
        const auto& columns = block.columns(body);
        for_stands(columns, own, [&](const stand_at& from) {
            const auto bits = std::bit_cast<uint32_t>(columns.surfaces[from.surface].height);
            own.resting.push_back(std::bit_cast<float>(bits + unfolded(differences[from.stand])));
        });
        if (!std::ranges::all_of(own.resting, [](float height) { return std::isfinite(height); }))
            input.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    }
    read_links(input, facts, body, input.bytes(total));
    read_refusals(input, facts, body);
    input.end();
}

void read_descents(byte_source input, square_facts& facts) {
    khaoz_nav_drop_trial trial{};
    trial.slice_seconds = input.value<float>();
    trial.slices = input.value<uint32_t>();
    trial.live_faces = input.value<uint32_t>();
    if (!valid_trial(trial))
        input.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    input.end();
    facts.trials.push_back(trial);
}

square_facts read_head(byte_source& head, std::span<const std::byte> bytes, const square_expected& expected) {
    if (head.value<uint32_t>() != square_magic)
        head.refuse(KHAOZ_NAV_PIECE_REASON_MAGIC);
    if (head.value<uint16_t>() != square_version || head.value<uint16_t>() != square_side)
        head.refuse(KHAOZ_NAV_PIECE_REASON_VERSION);
    square_facts facts;
    facts.x = head.value<int32_t>();
    facts.z = head.value<int32_t>();
    facts.frame = head.value<column_frame>();
    facts.rules = head.value<uint32_t>();
    const auto bodies = head.value<uint32_t>();
    if (head.value<uint32_t>() != bytes.size())
        head.refuse(KHAOZ_NAV_PIECE_REASON_SIZE);
    facts.hash = head.value<digest256>();
    if (facts.hash != square_hash(bytes))
        head.refuse(KHAOZ_NAV_PIECE_REASON_DAMAGED);
    if (facts.x != expected.x || facts.z != expected.z)
        head.refuse(KHAOZ_NAV_PIECE_REASON_SQUARE);
    using frame_bits = std::array<uint32_t, sizeof(column_frame) / sizeof(uint32_t)>;
    if (std::bit_cast<frame_bits>(facts.frame) != std::bit_cast<frame_bits>(expected.frame))
        head.refuse(KHAOZ_NAV_PIECE_REASON_FRAME);
    if (facts.rules != expected.rules)
        head.refuse(KHAOZ_NAV_PIECE_REASON_RULES);
    if (bodies != expected.bodies.size())
        head.refuse(KHAOZ_NAV_PIECE_REASON_BODY);
    return facts;
}

} // namespace

bool same_numbers(const khaoz_nav_body& a, const khaoz_nav_body& b) noexcept {
    const auto same = [](double x, double y) { return std::bit_cast<uint64_t>(x) == std::bit_cast<uint64_t>(y); };
    return same(a.radius, b.radius) && same(a.height, b.height) && same(a.surface_reach, b.surface_reach) &&
           same(a.step, b.step) && a.required_areas == b.required_areas && a.excluded_areas == b.excluded_areas &&
           a.checks_headroom == b.checks_headroom;
}

square_facts read_square(std::span<const std::byte> bytes, const square_expected& expected) {
    piece_position at{KHAOZ_NAV_PIECE_HEAD, 0, 0, 0};
    byte_source head(bytes, at);
    if (bytes.size() < lengths_offset || bytes.size() > square_bytes_limit)
        head.refuse(KHAOZ_NAV_PIECE_REASON_SIZE);
    auto facts = read_head(head, bytes, expected);
    const auto sections = shared_sections + body_sections * expected.bodies.size();
    const auto lengths = head.rows<uint32_t>(sections);
    std::vector<std::span<const std::byte>> contents;
    contents.reserve(sections);
    for (const auto length : lengths)
        contents.push_back(head.take(length));
    head.end();

    at.x = facts.x * square_side;
    at.z = facts.z * square_side;
    const auto section = [&](uint32_t name) {
        at.section = name;
        const std::size_t shared = name - uint32_t{KHAOZ_NAV_PIECE_BLOCKS};
        const auto of_body = shared + at.body * body_sections;
        return byte_source(contents[shared < shared_sections ? shared : of_body], at);
    };
    read_blocks(section(KHAOZ_NAV_PIECE_BLOCKS), facts);
    section(KHAOZ_NAV_PIECE_INPUTS).end();
    read_ground(section(KHAOZ_NAV_PIECE_GROUND), facts, at);
    for (const auto& body : expected.bodies) {
        read_descents(section(KHAOZ_NAV_PIECE_DESCENTS), facts);
        const auto own = section(KHAOZ_NAV_PIECE_OWN_COLUMNS);
        read_body({section(KHAOZ_NAV_PIECE_BODY), own}, facts, body, at);
        ++at.body;
    }
    settle_square(facts);
    return facts;
}

} // namespace khaoz::worlddata::nav
