#include "block_walk.hpp"
#include "descent_file.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <optional>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

constexpr unsigned every_set = unsigned{KHAOZ_NAV_FACE_ON_WAY} | KHAOZ_NAV_FACE_UPPER | KHAOZ_NAV_FACE_STEEP |
                               KHAOZ_NAV_FACE_LANDING | KHAOZ_NAV_FACE_SOURCE | KHAOZ_NAV_FACE_TARGET;

bool finite(khaoz_nav_vector vector) noexcept {
    return std::isfinite(vector.x) && std::isfinite(vector.y) && std::isfinite(vector.z);
}

/// Takes the next character from a text in UTF-8, or nothing where its bytes are none.
std::optional<char32_t> take_character(std::string_view& text) {
    constexpr std::array<char32_t, 5> least{0, 0, 0x80, 0x800, 0x10000};
    const auto first = static_cast<unsigned char>(text.front());
    const auto size = static_cast<std::size_t>(std::max(std::countl_one(first), 1));
    if (size > 4 || size > text.size() || std::countl_one(first) == 1)
        return {};
    char32_t letter = size == 1 ? first : first & (0x7fU >> size);
    for (const char next : text.substr(1, size - 1)) {
        const auto byte = static_cast<unsigned char>(next);
        if (std::countl_one(byte) != 1)
            return {};
        letter = letter << 6U | (byte & 0x3fU);
    }
    if (letter < least.at(size) || letter > 0x10ffff || (letter >= 0xd800 && letter < 0xe000))
        return {};
    text.remove_prefix(size);
    return letter;
}
/// What char.IsWhiteSpace of .NET says, because MovementSupportKey there takes no name of these alone.
bool is_white_space(char32_t letter) noexcept {
    constexpr std::array<std::pair<char32_t, char32_t>, 10> spaces{{{0x09, 0x0d},
                                                                    {0x20, 0x20},
                                                                    {0x85, 0x85},
                                                                    {0xa0, 0xa0},
                                                                    {0x1680, 0x1680},
                                                                    {0x2000, 0x200a},
                                                                    {0x2028, 0x2029},
                                                                    {0x202f, 0x202f},
                                                                    {0x205f, 0x205f},
                                                                    {0x3000, 0x3000}}};
    return std::ranges::any_of(spaces, [&](const auto& row) { return letter >= row.first && letter <= row.second; });
}
bool is_name(std::string_view text) {
    bool named = false;
    while (!text.empty()) {
        const auto letter = take_character(text);
        if (!letter)
            return false;
        named = named || !is_white_space(*letter);
    }
    return named;
}

/// The records of one block against its links and against themselves.
class record_check {
  public:
    record_check(const descent_facts& facts, const descent_names& names, piece_position at) noexcept
        : facts_(facts), names_(names), at_(at) {}

    void run(const column_facts& columns, const body_facts& body, std::vector<uint8_t>& used_owners) const {
        check_points();
        check_faces(used_owners);
        check_rounds();
        std::vector<uint8_t> used(facts_.faces.size());
        std::size_t next = 0;
        for_links(columns, body, [&](const stand_at& from, const link_facts& link) {
            if (!link.descends())
                return;
            const piece_position source{at_.section, at_.body, at_.x + from.x, at_.z + from.z};
            if (next == facts_.ways.size())
                refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, source);
            check_way(facts_.ways[next++], link, source, used);
        });
        if (next != facts_.ways.size())
            refuse(KHAOZ_NAV_PIECE_REASON_DESCENT);
        if (std::ranges::find(used, uint8_t{0}) != used.end())
            refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
    }

  private:
    [[noreturn]] void refuse(uint32_t reason) const { refuse_piece(reason, at_); }
    void require(bool good, uint32_t reason) const {
        if (!good)
            refuse(reason);
    }

    // Each point stands once, in the order in which the faces come to it.
    void check_points() const {
        std::vector<std::array<uint64_t, 3>> known;
        known.reserve(facts_.points.size());
        for (const auto& [x, y, z] : facts_.points) {
            require(std::isfinite(x) && std::isfinite(y) && std::isfinite(z), KHAOZ_NAV_PIECE_REASON_VALUE);
            known.push_back({std::bit_cast<uint64_t>(x), std::bit_cast<uint64_t>(y), std::bit_cast<uint64_t>(z)});
        }
        std::ranges::sort(known);
        require(std::ranges::adjacent_find(known) == known.end(), KHAOZ_NAV_PIECE_REASON_ORDER);
        std::size_t next = 0;
        for (const std::size_t corner : facts_.corners) {
            require(corner < facts_.points.size(), KHAOZ_NAV_PIECE_REASON_VALUE);
            require(corner <= next, KHAOZ_NAV_PIECE_REASON_ORDER);
            next += static_cast<std::size_t>(corner == next);
        }
        require(next == facts_.points.size(), KHAOZ_NAV_PIECE_REASON_ORDER);
    }

    // Ground comes first, by the name that finds it, then the sides of each solid.
    void check_faces(std::vector<uint8_t>& used_owners) const {
        const descent_face* last = nullptr;
        for (const auto& face : facts_.faces) {
            const bool flat = face.kind <= KHAOZ_NAV_FACE_POLYGON;
            const bool corners = face.kind == KHAOZ_NAV_FACE_TRIANGLE || face.ground ? face.corners == 3
                                 : flat                                              ? face.corners > 2
                                                                                     : face.corners == 0;
            require(face.kind <= KHAOZ_NAV_FACE_CYLINDER && corners && (flat || !face.ground) && face.part >= 0 &&
                        face.drift >= 0.0F && std::isfinite(face.drift) && face.owner < names_.owners.size() &&
                        face.installed_owner < names_.owners.size(),
                    KHAOZ_NAV_PIECE_REASON_VALUE);
            used_owners[face.owner] = used_owners[face.installed_owner] = 1;
            require(follows(last, face), KHAOZ_NAV_PIECE_REASON_ORDER);
            last = &face;
        }
    }
    [[nodiscard]] static bool follows(const descent_face* last, const descent_face& face) noexcept {
        if (face.ground)
            return !last || (last->ground && std::tie(last->address, last->part, last->owner) <
                                                 std::tie(face.address, face.part, face.owner));
        if (!last || last->ground)
            return face.address == 0;
        return face.address == last->address ? face.part > last->part : face.address == last->address + 1;
    }

    void check_rounds() const {
        std::size_t next = 0;
        for (const auto& face : facts_.faces) {
            if (face.kind <= KHAOZ_NAV_FACE_POLYGON)
                continue;
            const auto& [position, rotation, radius, half_length] = facts_.rounds[next++];
            double turned = 0.0;
            for (const double number : rotation)
                turned += number * number;
            require(finite(position) && std::isfinite(turned) && turned > 0.0 && radius > 0.0F &&
                        std::isfinite(radius) && half_length >= 0.0F && std::isfinite(half_length) &&
                        (face.kind != KHAOZ_NAV_FACE_SPHERE || half_length == 0.0F),
                    KHAOZ_NAV_PIECE_REASON_VALUE);
        }
    }

    void check_way(const descent_way& way, const link_facts& link, const piece_position& source,
                   std::vector<uint8_t>& used) const {
        const auto within = [](int first, int count, int column) { return column >= first && column - first < count; };
        const auto holds = [&](int x, int z) { return within(way.x, way.width, x) && within(way.z, way.height, z); };
        if (!holds(0, 0) || !holds(link.dx, link.dz))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, source);
        const auto columns = std::size_t{way.width} * std::size_t{way.height};
        if (columns % 8 != 0 && unsigned{facts_.fringe_of(way).back()} >> (columns % 8) != 0)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, source);
        unsigned found = 0;
        int last = -1;
        for (const auto [index, sets] : facts_.uses_of(way)) {
            if (index >= facts_.faces.size() || !possible(facts_.faces[index], sets))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, source);
            if (index <= last)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, source);
            last = index;
            used[index] = 1;
            found |= sets;
        }
        if (found != every_set || !has_whole_solids(way))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, source);
    }
    // A body looks for a solid by a face on its way, and then for every side of it. The uses go up by now.
    [[nodiscard]] bool has_whole_solids(const descent_way& way) const {
        const auto sides = [](const descent_face& face) {
            return static_cast<std::ptrdiff_t>(face.kind == KHAOZ_NAV_FACE_POLYGON);
        };
        const auto uses = facts_.uses_of(way);
        for (auto use = uses.begin(); use != uses.end();) {
            const auto& solid = facts_.faces[use->face];
            if (solid.ground) {
                ++use;
                continue;
            }
            std::ptrdiff_t left = 0;
            for (const auto& face : std::ranges::equal_range(facts_.faces, name_of(solid), {}, name_of))
                left += sides(face);
            bool on_way = false;
            for (; use != uses.end() && name_of(facts_.faces[use->face]) == name_of(solid); ++use) {
                left -= sides(facts_.faces[use->face]);
                on_way = on_way || (use->sets & KHAOZ_NAV_FACE_ON_WAY) != 0;
            }
            if (!on_way || left != 0)
                return false;
        }
        return true;
    }
    /// Solids stand behind all ground, each under its number.
    [[nodiscard]] static std::pair<bool, int64_t> name_of(const descent_face& face) noexcept {
        return {!face.ground, face.address};
    }
    [[nodiscard]] static bool possible(const descent_face& face, unsigned sets) noexcept {
        const auto in = [&](unsigned set) { return (sets & set) != 0; };
        if ((sets & ~every_set) != 0)
            return false;
        if (!in(KHAOZ_NAV_FACE_ON_WAY))
            return sets == 0 && !face.ground && face.kind == KHAOZ_NAV_FACE_POLYGON;
        if (!face.ground)
            return sets == KHAOZ_NAV_FACE_ON_WAY;
        return (!in(KHAOZ_NAV_FACE_SOURCE) || in(KHAOZ_NAV_FACE_UPPER)) &&
               (!in(KHAOZ_NAV_FACE_TARGET) || in(KHAOZ_NAV_FACE_LANDING)) &&
               (!in(KHAOZ_NAV_FACE_STEEP) || !in(KHAOZ_NAV_FACE_UPPER | KHAOZ_NAV_FACE_LANDING));
    }

    const descent_facts& facts_;
    const descent_names& names_;
    piece_position at_;
};

} // namespace

void check_descents(const square_facts& facts, uint32_t body, uint32_t section) {
    const auto& names = facts.names[body];
    const piece_position square{section, body, facts.x * square_side, facts.z * square_side};
    std::vector<uint8_t> used(names.owners.size());
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& block = facts.blocks[i];
        const auto place = facts.place(i);
        record_check(block.bodies[body].descents, names, {section, body, place.x * block_side, place.z * block_side})
            .run(block.columns(body), block.bodies[body], used);
    }
    for (const auto& owner : names.owners)
        if (!is_name(owner.world) || !is_name(owner.local))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, square);
    const auto ascends = [](const shape_owner& a, const shape_owner& b) { return !(a < b); };
    if (std::ranges::adjacent_find(names.owners, ascends) != names.owners.end() ||
        std::ranges::find(used, uint8_t{0}) != used.end())
        refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, square);
}

} // namespace khaoz::worlddata::nav
