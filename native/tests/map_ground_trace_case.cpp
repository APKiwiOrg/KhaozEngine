#include "map_ground_trace.hpp"

#include "worlddata/common/base64.hpp"

#include <numeric>

namespace map_ground_tests {
namespace {

constexpr std::array<int, 8> unit_tops{1, 1, 1, 2, 3, 5, 13, 1000000};
constexpr std::array<int, 8> unit_bottoms{1, 1, 1, 2, 7, 17, 64, 1000003};
constexpr std::int64_t two_to(unsigned power) { return static_cast<std::int64_t>(std::uint64_t{1} << power); }
constexpr std::array<std::int64_t, 18> far_slots{0,
                                                 1,
                                                 -1,
                                                 two_to(20),
                                                 -two_to(20),
                                                 two_to(31),
                                                 -two_to(33),
                                                 two_to(40),
                                                 -two_to(40),
                                                 two_to(56) - 1,
                                                 two_to(56),
                                                 -two_to(56),
                                                 two_to(57),
                                                 -two_to(57),
                                                 INT64_MAX / 64,
                                                 INT64_MIN / 64,
                                                 INT64_MAX,
                                                 INT64_MIN};

std::pair<int, int> reduced(random_source& random) noexcept {
    const int top = unit_tops[static_cast<std::size_t>(random.below(8))];
    const int bottom = unit_bottoms[static_cast<std::size_t>(random.below(8))];
    const int common = std::gcd(top, bottom);
    return {top / common, bottom / common};
}

bool present(const ground_case& made, int x, int z) noexcept {
    const auto at = static_cast<std::size_t>(std::int64_t{z} * made.width + x);
    return (made.presence[at / 64] & (std::uint64_t{1} << (at % 64))) != 0;
}

void set_present(ground_case& made, int at) noexcept {
    made.presence[static_cast<std::size_t>(at) / 64] |= std::uint64_t{1} << (static_cast<unsigned>(at) % 64U);
}

void choose_size(ground_case& made, theme of, int index, random_source& random) noexcept {
    if (of == theme::sizes) {
        made.width = index % 64 + 1;
        made.depth = index / 64 % 64 + 1;
    } else if (of == theme::large) {
        made.width = index % 4 == 3 ? 1 : 64;
        made.depth = index % 4 == 2 ? 1 : 64;
    } else {
        const int most = of == theme::divided ? 4 : 6;
        made.width = random.below(most) + 1;
        made.depth = random.below(most) + 1;
        if (random.chance(40))
            made.width = random.below(24) + 1;
    }
    made.min_x = random.below(64 - made.width + 1);
    made.min_z = random.below(64 - made.depth + 1);
    if (of == theme::far_away) {
        // The first nine slots stay representable with small units.
        const auto slot = [&random]() noexcept {
            const int count = random.chance(4) ? static_cast<int>(far_slots.size()) : 9;
            return far_slots[static_cast<std::size_t>(random.below(count))];
        };
        made.input.slot_x = slot();
        made.input.slot_z = slot();
    } else {
        made.input.slot_x = random.below(7) - 3;
        made.input.slot_z = random.below(7) - 3;
    }
}

void choose_refusal(ground_input& input, random_source& random) {
    switch (random.below(8)) {
    case 0:
        input.id = "other";
        break;
    case 1:
        input.role = 3;
        break;
    case 2:
        input.policy = 2;
        break;
    case 3:
        input.priority = random.below(5) - 2;
        break;
    case 4:
        input.role = 2;
        input.priority = random.below(3);
        break;
    case 5:
        input.policy = 1;
        input.rows = random.below(2);
        break;
    case 6:
        input.policy = 0;
        input.rows = random.below(3);
        input.datum = random.below(2);
        break;
    default:
        break;
    }
}

void choose_surface(ground_case& made, theme of, random_source& random) {
    auto& input = made.input;
    input.role = random.below(2);
    input.rows = random.below(2);
    input.policy = of == theme::legacy || (of != theme::divided && random.chance(5)) ? 1 : 0;
    if (of == theme::divided && random.chance(4))
        input.policy = 1;
    if (input.policy == 0) {
        std::tie(input.cell_top, input.cell_bottom) = reduced(random);
        std::tie(input.height_top, input.height_bottom) = reduced(random);
        if (of == theme::far_away && random.chance(4))
            std::tie(input.cell_top, input.cell_bottom) = std::pair{INT32_MAX, 1};
        if (of == theme::far_away && random.chance(6))
            std::tie(input.cell_top, input.cell_bottom) = std::pair{1, INT32_MAX};
        if (of == theme::heights && random.chance(3))
            std::tie(input.height_top, input.height_bottom) = std::pair{INT32_MAX, 1};
        if (of == theme::heights && random.chance(6))
            std::tie(input.height_top, input.height_bottom) = std::pair{1, INT32_MAX};
    } else {
        input.rows = 1;
    }
    if (of == theme::refusals)
        choose_refusal(input, random);
}

std::int32_t height(int pattern, random_source& random, int level) noexcept {
    switch (pattern) {
    case 0:
        return level;
    case 1:
        return level + random.below(401) - 200;
    case 2:
        return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(random.next()));
    case 3:
        return random.below(3) * 50;
    default:
        break;
    }
    constexpr std::array<std::int32_t, 6> ends{INT32_MIN, INT32_MAX, INT16_MIN, INT16_MAX, 1, 0};
    return ends[static_cast<std::size_t>(random.below(6))];
}

void choose_cell(const ground_case& made, theme of, std::span<std::uint8_t> cell, random_source& random) noexcept {
    const auto underlay = static_cast<unsigned>(random.chance(8) ? 0 : random.below(65536));
    const auto overlay = static_cast<unsigned>(random.chance(4) ? 0 : random.below(65536));
    cell[0] = static_cast<std::uint8_t>(underlay);
    cell[1] = static_cast<std::uint8_t>(underlay >> 8U);
    cell[2] = static_cast<std::uint8_t>(overlay);
    cell[3] = static_cast<std::uint8_t>(overlay >> 8U);
    const int cut = random.below(4);
    const int rotation = random.below(4);
    auto flags = static_cast<unsigned>(random.below(8));
    if (random.chance(3))
        flags |= 16U;
    if (made.input.policy == 1 && random.chance(5))
        flags |= 8U;
    int topology = random.chance(4) ? 1 + random.below(2) : 0;
    if (topology != 0 && cut == 1)
        topology = rotation % 2 == 0 ? 1 : 2;
    if (of == theme::refusals && random.chance(40))
        flags |= 8U;
    if (of == theme::refusals && random.chance(40))
        topology = 1 + random.below(2);
    cell[4] = static_cast<std::uint8_t>(cut);
    cell[5] = static_cast<std::uint8_t>(rotation);
    cell[6] = static_cast<std::uint8_t>(flags);
    cell[7] = static_cast<std::uint8_t>(topology);
}

void choose_ground(ground_case& made, theme of, random_source& random) {
    const int count = made.width * made.depth;
    made.heights.resize(static_cast<std::size_t>((std::int64_t{made.width} + 1) * (made.depth + 1)));
    const bool ends = of == theme::heights;
    int pattern = ends ? 2 + random.below(4) : random.below(6);
    if (!ends && pattern == 4)
        pattern = 5;
    const int level = random.below(2001) - 1000;
    for (auto& value : made.heights) {
        // Pattern five draws the kind of each corner, so one patch holds flat, sloped and steep cells.
        int drawn = pattern == 5 ? random.below(ends ? 5 : 4) : pattern;
        if (of == theme::far_away && drawn == 2)
            drawn = 1;
        value = height(drawn, random, level);
    }
    made.cells.resize(static_cast<std::size_t>(count) * 8);
    for (int i = 0; i < count; ++i)
        choose_cell(made, of, std::span(made.cells).subspan(static_cast<std::size_t>(i) * 8, 8), random);
    made.presence.assign(static_cast<std::size_t>((count + 63) / 64), 0);
    if (of == theme::sizes) {
        for (int i = random.below(4); i >= 0; --i)
            set_present(made, random.below(count));
        return;
    }
    const int sparse = of == theme::divided ? 3 : 8;
    for (int i = 0; i < count; ++i) {
        if (!random.chance(sparse))
            set_present(made, i);
    }
}

void choose_edges(ground_case& made, theme of, random_source& random) {
    int often = 12;
    if (of == theme::divided)
        often = 2;
    else if (of == theme::legacy || of == theme::far_away || of == theme::heights)
        often = 6;
    else if (of == theme::large)
        often = 3;
    constexpr std::array<int, 4> step_x{0, 1, 0, -1}, step_z{-1, 0, 1, 0};
    for (int z = 0; z < made.depth; ++z) {
        for (int x = 0; x < made.width; ++x) {
            if (!present(made, x, z))
                continue;
            for (int edge = 0; edge < 4; ++edge) {
                const int nx = x + step_x[static_cast<std::size_t>(edge)];
                const int nz = z + step_z[static_cast<std::size_t>(edge)];
                if (nx >= 0 && nx < made.width && nz >= 0 && nz < made.depth && present(made, nx, nz))
                    continue;
                if (!random.chance(often))
                    continue;
                int most = of == theme::divided || of == theme::sizes ? 63 : 7;
                if (random.chance(16))
                    most = 63;
                made.edges.push_back({x, z, edge, 2 + random.below(most)});
            }
        }
    }
}

void choose_request(ground_case& made, theme of, random_source& random) noexcept {
    auto& input = made.input;
    input.logical = random.chance(of == theme::legacy ? 2 : 10);
    if (of == theme::masks || random.chance(20)) {
        for (auto& row : input.mask.rows) {
            row = random.next();
            if (random.chance(2))
                row |= random.next();
        }
    }
    if (of == theme::masks && random.chance(3))
        input.max_faces = static_cast<std::uint32_t>(random.below(60));
    if (of == theme::refusals && random.chance(6))
        input.max_faces = static_cast<std::uint32_t>(random.below(8));
}

template <typename T> void append_little_endian(std::vector<std::byte>& into, T value) {
    for (std::size_t i = 0; i < sizeof(T); ++i)
        into.push_back(static_cast<std::byte>((static_cast<std::uint64_t>(value) >> (8 * i)) & 0xffU));
}

} // namespace

random_source::random_source(std::uint64_t seed, int index) noexcept
    : state_(seed + static_cast<std::uint64_t>(index) * 0x9e3779b97f4a7c15ULL) {
    if (state_ == 0)
        state_ = 1;
}

std::uint64_t random_source::next() noexcept {
    state_ ^= state_ >> 12U;
    state_ ^= state_ << 25U;
    state_ ^= state_ >> 27U;
    return state_ * 2685821657736338717ULL;
}

map::ground_surface ground_input::surface() const noexcept {
    return {id,
            {{{cell_top, cell_bottom}, {height_top, height_bottom}, static_cast<map::row_direction>(rows)},
             static_cast<std::uint8_t>(datum)},
            static_cast<std::uint8_t>(role),
            static_cast<std::uint8_t>(policy),
            priority};
}

std::string ground_case::wire() const {
    std::vector<std::byte> packed_heights, packed_cells, packed_presence;
    for (const auto value : heights)
        append_little_endian(packed_heights, std::bit_cast<std::uint32_t>(value));
    for (const auto value : cells)
        packed_cells.push_back(static_cast<std::byte>(value));
    for (const auto value : presence)
        append_little_endian(packed_presence, value);
    std::string text = R"({"key":{"surfaceId":"ground","slotX":")";
    text.append(std::to_string(input.slot_x)).append(R"(","slotZ":")").append(std::to_string(input.slot_z));
    text.append(R"("},"cellMinX":)").append(std::to_string(min_x)).append(R"(,"cellMinZ":)");
    text.append(std::to_string(min_z)).append(R"(,"width":)").append(std::to_string(width));
    text.append(R"(,"depth":)").append(std::to_string(depth)).append(R"(,"heights":")");
    khaoz::worlddata::append_base64(text, packed_heights);
    text.append(R"(","cells":")");
    khaoz::worlddata::append_base64(text, packed_cells);
    text.append(R"(","presence":")");
    khaoz::worlddata::append_base64(text, packed_presence);
    text.append(R"(","cornerDependencies":[],"edgeSubdivisions":[)");
    for (std::size_t i = 0; i < edges.size(); ++i) {
        const auto& item = edges[i];
        text.append(i == 0 ? "" : ",").append(R"({"cellX":)").append(std::to_string(item.x));
        text.append(R"(,"cellZ":)").append(std::to_string(item.z)).append(R"(,"edge":)");
        text.append(std::to_string(item.edge)).append(R"(,"segments":)").append(std::to_string(item.segments));
        text.append("}");
    }
    text.append(R"(],"records":[]})");
    return text;
}

ground_case make_case(theme of, int index) {
    random_source random(0x6b656d6170ULL + static_cast<std::uint64_t>(of) * 0x100000001b3ULL, index);
    ground_case made;
    choose_size(made, of, index, random);
    choose_surface(made, of, random);
    choose_ground(made, of, random);
    choose_edges(made, of, random);
    choose_request(made, of, random);
    return made;
}

} // namespace map_ground_tests
