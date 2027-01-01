#include "descent_cut.hpp"
#include "block_walk.hpp"
#include "descent_file.hpp"
#include "piece_refusal.hpp"

#include <algorithm>
#include <map>
#include <optional>
#include <set>

namespace khaoz::worlddata::nav {
namespace {

/// The records to write are named as part of the maps.
constexpr uint32_t map_section = KHAOZ_NAV_PIECE_MAP;
constexpr int32_t last_short = std::numeric_limits<int16_t>::max();

template <class T> std::span<const T> part(const T* rows, uint32_t first, std::size_t count) noexcept {
    return std::span(rows, first + count).subspan(first);
}
bool inside(uint32_t first, std::size_t count, uint32_t all) noexcept {
    return first <= all && count <= std::size_t{all} - first;
}
std::size_t points_of(const khaoz_nav_descent_face& face, bool drifted) noexcept {
    return std::size_t{face.point_count} + (drifted && face.ground != 0 ? 3 : 0);
}
std::size_t fringe_bytes(const khaoz_nav_column_box& way) noexcept {
    return (static_cast<std::size_t>(way.width) * static_cast<std::size_t>(way.height) + 7) / 8;
}

std::array<uint64_t, 3> bits_of(const khaoz_nav_shape_point& point) noexcept {
    return {std::bit_cast<uint64_t>(point.x), std::bit_cast<uint64_t>(point.y), std::bit_cast<uint64_t>(point.z)};
}

} // namespace

bool given_descents::valid(const khaoz_nav_descents& rows) noexcept {
    if (rows.drifted > 1 || rows.reserved != 0)
        return false;
    const auto owners = std::span(rows.owners, rows.owner_count);
    uint64_t text = 0;
    for (const auto& owner : owners) {
        text += uint64_t{owner.world_bytes} + owner.local_bytes;
        if (text > rows.name_bytes)
            return false;
    }
    const auto fits = [](int32_t side) { return side > 0 && static_cast<std::size_t>(side) <= short_limit; };
    return std::ranges::all_of(std::span(rows.drops, rows.drop_count),
                               [&](const khaoz_nav_descent& drop) {
                                   return fits(drop.way.width) && fits(drop.way.height) &&
                                          inside(drop.first_face, drop.face_count, rows.face_count) &&
                                          inside(drop.first_fringe, fringe_bytes(drop.way), rows.fringe_bytes);
                               }) &&
           std::ranges::all_of(std::span(rows.faces, rows.face_count), [&](const khaoz_nav_descent_face& face) {
               return face.ground <= 1 && face.reserved == 0 && face.owner < rows.owner_count &&
                      (rows.drifted == 0 || face.installed_owner < rows.owner_count) &&
                      inside(face.first_point, points_of(face, rows.drifted != 0), rows.point_count);
           });
}

given_descents::given_descents(const khaoz_nav_descents& rows, const map& owner, direction first)
    : rows_(rows), owner_(owner), first_(first) {
    const auto text = std::span(rows.names, rows.name_bytes);
    std::size_t at = 0;
    const auto next = [&](uint32_t bytes) {
        const auto from = text.subspan(at, bytes);
        at += bytes;
        return std::string(from.begin(), from.end());
    };
    for (const auto& names : std::span(rows.owners, rows.owner_count)) {
        auto world = next(names.world_bytes);
        owners_.push_back({std::move(world), next(names.local_bytes)});
    }
}

given_descents::stand given_descents::stand_of(node cell) const noexcept {
    const auto state = owner_.cell(cell);
    int rank = state.accepted ? 0 : -1;
    for (const auto& grid : owner_.layers) {
        const auto other = grid.cell(cell.x, cell.z);
        rank += static_cast<int>(state.accepted && other.accepted && other.surface < state.surface);
    }
    return {cell.x + first_.x, cell.z + first_.z, rank};
}

std::vector<given_descents::way_ends> given_descents::drops_in(const square_facts& facts, uint32_t body) const {
    std::vector<way_ends> drops;
    const auto square = facts.place(0);
    for (uint32_t i = 0; i < rows_.drop_count; ++i) {
        const auto& drop = rows_.drops[i];
        const auto* grid = owner_.layer_at(drop.from_layer);
        if (!grid || !grid->contains(drop.from_x, drop.from_z))
            refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, {map_section, body});
        const auto from = stand_of({drop.from_layer, drop.from_x, drop.from_z});
        if (!same_square(block_of(from.x, from.z), square))
            continue;
        const auto to = stand_of({drop.to_layer, drop.to_x, drop.to_z});
        if (from.rank < 0 || to.rank < 0)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, {map_section, body, from.x, from.z});
        if (drop.face_count > drop_faces_limit)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, {map_section, body, from.x, from.z});
        drops.push_back({from, to, i});
    }
    return drops;
}

void given_descents::name_owners(std::span<const uint32_t> drops, descent_names& names,
                                 std::vector<uint16_t>& numbers) const {
    std::set<shape_owner> used;
    const auto for_faces = [&](auto visit) {
        for (const auto drop : drops)
            for (const auto& face : part(rows_.faces, rows_.drops[drop].first_face, rows_.drops[drop].face_count)) {
                visit(face.owner);
                if (names.drifted)
                    visit(face.installed_owner);
            }
    };
    for_faces([&](uint32_t owner) { used.insert(owners_[owner]); });
    names.owners.assign(used.begin(), used.end());
    numbers.assign(owners_.size(), 0);
    for_faces([&](uint32_t owner) {
        numbers[owner] = static_cast<uint16_t>(std::ranges::lower_bound(names.owners, owners_[owner], std::less{}) -
                                               names.owners.begin());
    });
}

/// Puts the faces of the drops of one block together, each once.
class given_descents::block_records {
  public:
    block_records(const khaoz_nav_descents& rows, std::span<const uint16_t> owners, piece_position at)
        : rows_(rows), owners_(owners), at_(at) {}

    [[nodiscard]] descent_facts make(std::span<const way_ends> drops) {
        if (drops.size() > short_limit)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at_);
        for (const auto& drop : drops)
            name_faces(drop);
        add_faces();
        for (const auto& drop : drops)
            add_way(drop);
        return std::move(facts_);
    }

  private:
    struct face_name {
        bool solid;
        int64_t address;
        int32_t part;
        uint16_t owner;
        friend auto operator<=>(const face_name&, const face_name&) = default;
    };
    struct named_face {
        uint32_t row;
        uint16_t number;
    };

    [[nodiscard]] std::span<const khaoz_nav_descent_face> faces_of(const way_ends& drop) const noexcept {
        const auto& row = rows_.drops[drop.drop];
        return part(rows_.faces, row.first_face, row.face_count);
    }
    [[nodiscard]] std::span<const khaoz_nav_shape_point>
    points_of_face(const khaoz_nav_descent_face& face) const noexcept {
        return part(rows_.points, face.first_point, points_of(face, drifted()));
    }
    [[nodiscard]] bool drifted() const noexcept { return rows_.drifted != 0; }
    [[nodiscard]] face_name name_of(const khaoz_nav_descent_face& face) const noexcept {
        const bool ground = face.ground != 0;
        return {!ground, face.address, face.part, ground ? owners_[face.owner] : uint16_t{0}};
    }

    void name_faces(const way_ends& drop) {
        for (const auto& face : faces_of(drop)) {
            const auto row = static_cast<uint32_t>(&face - rows_.faces);
            const auto [known, first] = names_.try_emplace(name_of(face), named_face{row, 0});
            if (names_.size() > block_faces_limit)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at_);
            // Two faces that a name fits would leave open which one the body stands on.
            if (!first && !same(rows_.faces[known->second.row], face))
                refuse_piece(KHAOZ_NAV_PIECE_REASON_ORDER, {at_.section, at_.body, drop.from.x, drop.from.z});
        }
    }
    [[nodiscard]] bool same(const khaoz_nav_descent_face& a, const khaoz_nav_descent_face& b) const {
        const auto installed = [&](const khaoz_nav_descent_face& face) {
            return drifted() ? std::tuple(face.leaf, face.feature, std::bit_cast<uint32_t>(face.drift),
                                          owners_[face.installed_owner])
                             : std::tuple(int32_t{0}, int32_t{0}, uint32_t{0}, uint16_t{0});
        };
        const auto shape = [](const khaoz_nav_descent_face& face) {
            return std::array{face.position.x,  face.position.y,  face.position.z, face.rotation[0], face.rotation[1],
                              face.rotation[2], face.rotation[3], face.radius,     face.half_length};
        };
        return a.kind == b.kind && a.point_count == b.point_count && owners_[a.owner] == owners_[b.owner] &&
               installed(a) == installed(b) && std::ranges::equal(shape(a), shape(b), same_bits) &&
               std::ranges::equal(points_of_face(a), points_of_face(b), {}, bits_of, bits_of);
    }

    void add_faces() {
        std::optional<int64_t> solid;
        int64_t solids = -1;
        for (auto& [name, known] : names_) {
            const auto& row = rows_.faces[known.row];
            if (name.solid && solid != name.address) {
                solid = name.address;
                ++solids;
            }
            known.number = static_cast<uint16_t>(facts_.faces.size());
            descent_face face;
            face.address = name.solid ? solids : name.address;
            face.part = row.part;
            face.kind = row.kind;
            face.ground = !name.solid;
            face.owner = face.installed_owner = owners_[row.owner];
            if (drifted()) {
                face.leaf = row.leaf;
                face.feature = row.feature;
                face.drift = row.drift;
                face.installed_owner = owners_[row.installed_owner];
            }
            if (row.point_count > short_limit)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at_);
            face.corners = static_cast<uint16_t>(row.point_count);
            face.first = static_cast<uint32_t>(facts_.corners.size());
            for (const auto& point : points_of_face(row))
                facts_.corners.push_back(number_of(point));
            if (row.kind > KHAOZ_NAV_FACE_POLYGON) {
                face.first = static_cast<uint32_t>(facts_.rounds.size());
                facts_.rounds.push_back({row.position,
                                         {row.rotation[0], row.rotation[1], row.rotation[2], row.rotation[3]},
                                         row.radius,
                                         row.half_length});
            }
            facts_.faces.push_back(face);
        }
    }
    [[nodiscard]] uint16_t number_of(const khaoz_nav_shape_point& point) {
        const auto [known, first] = points_.try_emplace(bits_of(point), static_cast<uint16_t>(facts_.points.size()));
        if (first) {
            if (facts_.points.size() >= short_limit)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, at_);
            facts_.points.push_back(point);
        }
        return known->second;
    }

    void add_way(const way_ends& drop) {
        const auto& row = rows_.drops[drop.drop];
        const piece_position source{at_.section, at_.body, drop.from.x, drop.from.z};
        const auto along = [&](int32_t column, int32_t from) {
            const auto away = int64_t{column} - from;
            if (away < -last_short || away > last_short)
                refuse_piece(KHAOZ_NAV_PIECE_REASON_VALUE, source);
            return static_cast<int16_t>(away);
        };
        descent_way way{along(row.way.x, row.from_x), along(row.way.z, row.from_z),
                        static_cast<uint16_t>(row.way.width), static_cast<uint16_t>(row.way.height)};
        way.first_use = static_cast<uint32_t>(facts_.uses.size());
        way.use_count = row.face_count;
        way.first_fringe = facts_.fringe.size();
        for (const auto& face : faces_of(drop))
            facts_.uses.push_back({names_.at(name_of(face)).number, face.sets});
        std::ranges::sort(std::span(facts_.uses).subspan(way.first_use), {}, &face_use::face);
        const auto bits = part(rows_.fringe, row.first_fringe, way.fringe_bytes());
        facts_.fringe.insert(facts_.fringe.end(), bits.begin(), bits.end());
        facts_.ways.push_back(way);
    }

    const khaoz_nav_descents& rows_;
    std::span<const uint16_t> owners_;
    piece_position at_;
    std::map<face_name, named_face> names_;
    std::map<std::array<uint64_t, 3>, uint16_t> points_;
    descent_facts facts_;
};

void given_descents::add_to(square_facts& facts, uint32_t body) const {
    const auto drops = drops_in(facts, body);
    const auto key = [](const way_ends& drop) {
        return std::tuple(drop.from.z, drop.from.x, drop.from.rank, drop.to.z, drop.to.x, drop.to.rank);
    };
    std::map<decltype(key(drops[0])), uint32_t> known;
    for (uint32_t i = 0; i < drops.size(); ++i)
        if (!known.try_emplace(key(drops[i]), i).second)
            refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, {map_section, body, drops[i].from.x, drops[i].from.z});

    std::array<std::vector<way_ends>, square_blocks> of_block;
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& block = facts.blocks[i];
        const auto place = facts.place(i);
        for_links(block.columns(body), block.bodies[body], [&](const stand_at& at, const link_facts& link) {
            if (!link.descends())
                return;
            const stand from{place.x * block_side + at.x, place.z * block_side + at.z, at.rank};
            const stand to{from.x + link.dx, from.z + link.dz, link.rank};
            const auto found = known.find(key({from, to, 0}));
            if (found == known.end())
                refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, {map_section, body, from.x, from.z});
            of_block.at(i).push_back(drops[found->second]);
            known.erase(found);
        });
    }
    if (!known.empty()) {
        const auto& left = drops[known.begin()->second];
        refuse_piece(KHAOZ_NAV_PIECE_REASON_DESCENT, {map_section, body, left.from.x, left.from.z});
    }

    auto& names = facts.names.emplace_back();
    std::vector<uint32_t> written;
    written.reserve(drops.size());
    for (const auto& drop : drops)
        written.push_back(drop.drop);
    names.drifted = rows_.drifted != 0 && !drops.empty();
    std::vector<uint16_t> numbers;
    name_owners(written, names, numbers);
    const auto longest = [](const shape_owner& owner) { return std::max(owner.world.size(), owner.local.size()); };
    if (names.owners.size() > short_limit ||
        std::ranges::any_of(names.owners, [&](const auto& owner) { return longest(owner) > short_limit; }))
        refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT, {map_section, body, facts.x * square_side, facts.z * square_side});
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto place = facts.place(i);
        if (const auto& own = of_block.at(i); !own.empty())
            facts.blocks[i].bodies[body].descents =
                block_records(rows_, numbers, {map_section, body, place.x * block_side, place.z * block_side})
                    .make(own);
    }
    check_descents(facts, body, map_section);
}

} // namespace khaoz::worlddata::nav
