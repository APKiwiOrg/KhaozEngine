#include "nav_slope_records.hpp"

#include <algorithm>
#include <array>
#include <cstddef>

namespace nav_test {
namespace {

namespace nav = khaoz::worlddata::nav;

constexpr int tile_side = 4;
constexpr uint8_t on_way = KHAOZ_NAV_FACE_ON_WAY;
constexpr uint8_t upper = on_way | KHAOZ_NAV_FACE_UPPER;
constexpr uint8_t landing = on_way | KHAOZ_NAV_FACE_LANDING;

enum owner_number : uint8_t { ground_owner, rock_owner, installed_owner };

struct tile {
    int x, z;

    [[nodiscard]] int64_t address() const noexcept {
        return static_cast<int64_t>(static_cast<uint64_t>(static_cast<uint32_t>(x)) << 32U | static_cast<uint32_t>(z));
    }
};

/// One triangle of a tile, and what it is to the drop.
struct ground_part {
    int32_t part;
    uint8_t sets;
};

/// Adds the faces of one record. What a face is depends on its name alone.
class record_maker {
  public:
    explicit record_maker(slope_records& records) : records_(records) {}

    void ground(tile at, ground_part what) {
        const auto part = what.part;
        auto face = next(KHAOZ_NAV_FACE_TRIANGLE);
        face.sets = what.sets;
        face.address = at.address();
        face.part = part;
        face.ground = 1;
        face.point_count = 3;
        const std::array<khaoz_nav_shape_point, 3> authored{
            {corner(at.x, at.z, part), corner(at.x + 1, at.z, part), corner(at.x, at.z + 1, part)}};
        for (auto point : authored) {
            // No float holds what the shapes hold of a corner that was packed.
            if (records_.drifted)
                point.y += 1e-4;
            records_.points.push_back(point);
        }
        if (records_.drifted) {
            records_.points.insert(records_.points.end(), authored.begin(), authored.end());
            place(face, at, installed_owner);
        }
        records_.faces.push_back(face);
    }
    /// A wedge with one side on the way and one beside it.
    void solid(tile at) {
        for (int32_t part = 0; part < 2; ++part) {
            auto face = next(KHAOZ_NAV_FACE_POLYGON);
            face.sets = part == 0 ? on_way : uint8_t{0};
            face.address = 7 * at.address() + 3;
            face.part = part;
            face.point_count = 4;
            for (const auto& [x, z] : {std::pair{0, 0}, {1, 0}, {1, 1}, {0, 1}})
                records_.points.push_back(corner(at.x + x, at.z + part + z, 3 + part));
            side(face, at);
        }
    }
    void round(tile at, uint8_t kind) {
        auto face = next(kind);
        face.sets = on_way;
        face.address = 7 * at.address() + 3 + kind;
        face.position = {static_cast<float>(at.x), 1.0F, static_cast<float>(at.z)};
        face.rotation[3] = 1.0F;
        face.radius = 0.5F;
        face.half_length = kind == KHAOZ_NAV_FACE_SPHERE ? 0.0F : 0.75F;
        side(face, at);
    }

  private:
    static khaoz_nav_shape_point corner(int x, int z, int32_t part) noexcept {
        return {static_cast<double>(static_cast<float>(x) * 1.3F),
                static_cast<double>(static_cast<float>(part) * 0.7F + static_cast<float>(x + z) * 0.01F),
                static_cast<double>(static_cast<float>(z) * 1.3F)};
    }
    [[nodiscard]] khaoz_nav_descent_face next(uint8_t kind) const noexcept {
        khaoz_nav_descent_face face{};
        face.kind = kind;
        face.first_point = static_cast<uint32_t>(records_.points.size());
        face.owner = face.installed_owner = ground_owner;
        return face;
    }
    void side(khaoz_nav_descent_face& face, tile at) {
        face.owner = face.installed_owner = rock_owner;
        if (records_.drifted)
            place(face, at, rock_owner);
        records_.faces.push_back(face);
    }
    static void place(khaoz_nav_descent_face& face, tile at, owner_number owner) noexcept {
        face.leaf = -1;
        face.feature = 100 * at.x + 10 * at.z + face.part;
        face.drift = 0.001F;
        face.installed_owner = owner;
    }

    slope_records& records_;
};

int down(int value, int by) noexcept { return value / by - static_cast<int>(value % by < 0); }
tile tile_of(int x, int z) noexcept { return {down(x, tile_side), down(z, tile_side)}; }

} // namespace

khaoz_nav_descents slope_records::rows() const {
    names_.clear();
    owner_rows_.clear();
    for (const auto& [world, local] : owners) {
        owner_rows_.push_back({static_cast<uint32_t>(world.size()), static_cast<uint32_t>(local.size())});
        for (const auto* name : {&world, &local})
            for (const char letter : *name)
                names_.push_back(static_cast<uint8_t>(letter));
    }
    const auto count = [](const auto& list) { return static_cast<uint32_t>(list.size()); };
    return {
        drops.data(), faces.data(),  points.data(), owner_rows_.data(), names_.data(), fringe.data(),     count(drops),
        count(faces), count(points), count(owners), count(names_),      count(fringe), drifted ? 1U : 0U, 0};
}

std::span<const khaoz_nav_descent_face> slope_records::faces_of(const khaoz_nav_descent& drop) const {
    return std::span(faces).subspan(drop.first_face, drop.face_count);
}
std::span<const khaoz_nav_shape_point> slope_records::points_of(const khaoz_nav_descent_face& face) const {
    return std::span(points).subspan(face.first_point, face.point_count + (drifted && face.ground != 0 ? 3U : 0U));
}
std::span<const uint8_t> slope_records::fringe_of(const khaoz_nav_descent& drop) const {
    const auto columns = static_cast<std::size_t>(drop.way.width) * static_cast<std::size_t>(drop.way.height);
    return std::span(fringe).subspan(drop.first_fringe, (columns + 7) / 8);
}

slope_records make_up_records(const nav::map& owner, bool drifted) {
    slope_records records;
    records.drifted = drifted;
    records.owners = {{"world", "ground"}, {"world", "rock"}, {"world", "ground/0"}};
    record_maker make(records);
    for (std::size_t layer = 0; layer < owner.layers.size(); ++layer) {
        const auto& grid = owner.layers[layer].grid;
        for (int z = 0; z < grid.height; ++z)
            for (int x = 0; x < grid.width; ++x)
                for (const auto& link : owner.links({static_cast<int32_t>(layer), x, z})) {
                    if (link.kind != KHAOZ_NAV_LINK_DROP || link.terrain == 0)
                        continue;
                    khaoz_nav_descent drop{link.from_layer, x, z, link.to_layer, link.to_x, link.to_z, {}, 0, 0, 0};
                    drop.first_face = static_cast<uint32_t>(records.faces.size());
                    drop.first_fringe = static_cast<uint32_t>(records.fringe.size());
                    const auto from = tile_of(x, z);
                    const auto to = tile_of(link.to_x, link.to_z);
                    const auto middle = tile_of((x + link.to_x) / 2, (z + link.to_z) / 2);
                    make.ground(from, {0, upper | KHAOZ_NAV_FACE_SOURCE});
                    make.ground(from, {3, upper});
                    make.ground(to, {1, landing | KHAOZ_NAV_FACE_TARGET});
                    make.ground(middle, {2, on_way | KHAOZ_NAV_FACE_STEEP});
                    if (x % 2 == 0)
                        make.solid(middle);
                    if (x % 3 == 0)
                        make.round(middle, static_cast<uint8_t>(KHAOZ_NAV_FACE_SPHERE + x % 9 / 3));
                    drop.face_count = static_cast<uint32_t>(records.faces.size()) - drop.first_face;
                    const int x0 = std::max(std::min(x, link.to_x) - 2, 0);
                    const int z0 = std::max(std::min(z, link.to_z) - 2, 0);
                    drop.way = {x0, z0, std::min(std::max(x, link.to_x) + 3, grid.width) - x0,
                                std::min(std::max(z, link.to_z) + 3, grid.height) - z0};
                    const int columns = drop.way.width * drop.way.height;
                    for (int first = 0; first < columns; first += 8)
                        records.fringe.push_back(
                            static_cast<uint8_t>((0x5aU + static_cast<unsigned>(x + first)) &
                                                 (0xffU >> static_cast<unsigned>(std::max(0, first + 8 - columns)))));
                    records.drops.push_back(drop);
                }
    }
    return records;
}

} // namespace nav_test
