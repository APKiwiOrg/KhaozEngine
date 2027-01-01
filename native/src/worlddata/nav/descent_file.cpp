#include "descent_file.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <numeric>

namespace khaoz::worlddata::nav {
namespace {

/// Beside the kind of a face.
constexpr uint8_t ground_bit = 0x80;
constexpr std::size_t round_numbers = 9;

bool single(double value) noexcept {
    return std::abs(value) <= std::numeric_limits<float>::max() &&
           std::bit_cast<uint64_t>(static_cast<double>(static_cast<float>(value))) == std::bit_cast<uint64_t>(value);
}
/// Whether floats hold a point exactly, which then takes half the room.
bool single(const khaoz_nav_shape_point& point) noexcept {
    return single(point.x) && single(point.y) && single(point.z);
}

/// All X, then all Y and all Z of one kind of point.
template <class T> struct axis_rows {
    std::array<std::vector<T>, 3> axes;

    void add(const std::array<T, 3>& point) {
        for (std::size_t i = 0; i < point.size(); ++i)
            axes.at(i).push_back(point.at(i));
    }
    void write(byte_sink& sink) const {
        for (const auto& axis : axes)
            sink.planes(axis);
    }
    void read(byte_source& input, std::size_t count) {
        for (auto& axis : axes)
            axis = input.planes<T>(count);
    }
};

/// The numbers of every record of a body, block by block. The writer and the reader go through them in this order.
struct record_rows {
    std::vector<uint16_t> ways, faces, points; ///< How many each block with a record has.
    std::vector<uint8_t> singles;
    axis_rows<uint32_t> single_points;
    axis_rows<uint64_t> double_points;
    std::vector<uint8_t> kinds;
    std::vector<int64_t> addresses;
    std::vector<int32_t> parts;
    std::vector<uint16_t> owners;
    std::vector<uint16_t> corner_counts; ///< Of the polygons alone.
    std::vector<uint16_t> installed;     ///< This and the next three only with drift.
    std::vector<int32_t> leaves, features;
    std::vector<uint32_t> drifts;
    std::vector<uint16_t> corners;
    std::vector<uint32_t> rounds;
    std::vector<int16_t> first_x, first_z;
    std::vector<uint16_t> widths, heights, use_counts, used;
    std::vector<uint8_t> sets, fringe;

    void add(const descent_facts& facts, bool drifted) {
        ways.push_back(static_cast<uint16_t>(facts.ways.size()));
        faces.push_back(static_cast<uint16_t>(facts.faces.size()));
        points.push_back(static_cast<uint16_t>(facts.points.size()));
        for (const auto& point : facts.points) {
            singles.push_back(static_cast<uint8_t>(single(point)));
            if (singles.back() != 0)
                single_points.add({bits(static_cast<float>(point.x)), bits(static_cast<float>(point.y)),
                                   bits(static_cast<float>(point.z))});
            else
                double_points.add({std::bit_cast<uint64_t>(point.x), std::bit_cast<uint64_t>(point.y),
                                   std::bit_cast<uint64_t>(point.z)});
        }
        for (const auto& face : facts.faces) {
            kinds.push_back(static_cast<uint8_t>(unsigned{face.kind} | (face.ground ? unsigned{ground_bit} : 0U)));
            addresses.push_back(face.address);
            parts.push_back(face.part);
            owners.push_back(face.owner);
            if (face.kind == KHAOZ_NAV_FACE_POLYGON)
                corner_counts.push_back(face.corners);
            if (drifted) {
                installed.push_back(face.installed_owner);
                leaves.push_back(face.leaf);
                features.push_back(face.feature);
                drifts.push_back(bits(face.drift));
            }
        }
        corners.insert(corners.end(), facts.corners.begin(), facts.corners.end());
        for (const auto& round : facts.rounds)
            for (const float number :
                 {round.position.x, round.position.y, round.position.z, round.rotation[0], round.rotation[1],
                  round.rotation[2], round.rotation[3], round.radius, round.half_length})
                rounds.push_back(bits(number));
        for (const auto& way : facts.ways) {
            first_x.push_back(way.x);
            first_z.push_back(way.z);
            widths.push_back(way.width);
            heights.push_back(way.height);
            use_counts.push_back(static_cast<uint16_t>(way.use_count));
        }
        for (const auto& use : facts.uses) {
            used.push_back(use.face);
            sets.push_back(use.sets);
        }
        fringe.insert(fringe.end(), facts.fringe.begin(), facts.fringe.end());
    }

    void write(byte_sink& sink, bool drifted) const {
        sink.planes(ways);
        sink.planes(faces);
        sink.planes(points);
        sink.bits(singles);
        single_points.write(sink);
        double_points.write(sink);
        sink.bytes(kinds);
        sink.planes(addresses);
        sink.planes(parts);
        sink.planes(owners);
        sink.planes(corner_counts);
        if (drifted) {
            sink.planes(installed);
            sink.planes(leaves);
            sink.planes(features);
            sink.planes(drifts);
        }
        sink.planes(corners);
        sink.planes(rounds);
        sink.planes(first_x);
        sink.planes(first_z);
        sink.planes(widths);
        sink.planes(heights);
        sink.planes(use_counts);
        sink.planes(used);
        sink.bytes(sets);
        sink.bytes(fringe);
    }

    void read(byte_source& input, std::size_t blocks, bool drifted) {
        ways = input.planes<uint16_t>(blocks);
        faces = input.planes<uint16_t>(blocks);
        points = input.planes<uint16_t>(blocks);
        if (std::ranges::find(ways, uint16_t{0}) != ways.end())
            input.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
        if (std::ranges::any_of(faces, [](uint16_t count) { return count > block_faces_limit; }))
            input.refuse(KHAOZ_NAV_PIECE_REASON_COUNT);
        singles = input.bits(sum(points));
        const auto exact = static_cast<std::size_t>(std::ranges::count(singles, uint8_t{1}));
        single_points.read(input, exact);
        double_points.read(input, singles.size() - exact);
        read_faces(input, sum(faces), drifted);
        const auto drops = sum(ways);
        first_x = input.planes<int16_t>(drops);
        first_z = input.planes<int16_t>(drops);
        widths = input.planes<uint16_t>(drops);
        heights = input.planes<uint16_t>(drops);
        use_counts = input.planes<uint16_t>(drops);
        if (std::ranges::any_of(use_counts, [](uint16_t count) { return count > drop_faces_limit; }))
            input.refuse(KHAOZ_NAV_PIECE_REASON_COUNT);
        used = input.planes<uint16_t>(sum(use_counts));
        sets = input.bytes(used.size());
        std::size_t bytes = 0;
        for (std::size_t i = 0; i < drops; ++i)
            bytes += descent_way{0, 0, widths[i], heights[i]}.fringe_bytes();
        fringe = input.bytes(bytes);
    }

    [[nodiscard]] static std::size_t sum(const std::vector<uint16_t>& counts) {
        return std::accumulate(counts.begin(), counts.end(), std::size_t{0});
    }

  private:
    static uint32_t bits(float number) noexcept { return std::bit_cast<uint32_t>(number); }

    void read_faces(byte_source& input, std::size_t count, bool drifted) {
        kinds = input.bytes(count);
        addresses = input.planes<int64_t>(count);
        parts = input.planes<int32_t>(count);
        owners = input.planes<uint16_t>(count);
        const auto of = [&](uint8_t kind) {
            return static_cast<std::size_t>(
                std::ranges::count_if(kinds, [&](uint8_t row) { return (row & ~unsigned{ground_bit}) == kind; }));
        };
        corner_counts = input.planes<uint16_t>(of(KHAOZ_NAV_FACE_POLYGON));
        if (drifted) {
            installed = input.planes<uint16_t>(count);
            leaves = input.planes<int32_t>(count);
            features = input.planes<int32_t>(count);
            drifts = input.planes<uint32_t>(count);
        }
        const auto ground =
            static_cast<std::size_t>(std::ranges::count_if(kinds, [](uint8_t row) { return (row & ground_bit) != 0; }));
        corners =
            input.planes<uint16_t>(3 * of(KHAOZ_NAV_FACE_TRIANGLE) + sum(corner_counts) + (drifted ? 3 * ground : 0));
        const auto flat = of(KHAOZ_NAV_FACE_TRIANGLE) + of(KHAOZ_NAV_FACE_POLYGON);
        rounds = input.planes<uint32_t>(round_numbers * (count - flat));
    }
};

/// Gives each block the next of the rows that were read for all of them.
class record_cutter {
  public:
    record_cutter(const record_rows& rows, bool drifted) noexcept : rows_(rows), drifted_(drifted) {}

    /// Returns whether each point has the one form that the file knows.
    bool next(descent_facts& facts) {
        const bool plain = add_points(facts, rows_.points[block_]);
        for (unsigned left = rows_.faces[block_]; left > 0; --left)
            add_face(facts);
        for (unsigned left = rows_.ways[block_]; left > 0; --left)
            add_way(facts);
        ++block_;
        return plain;
    }

  private:
    static float number(uint32_t bits) noexcept { return std::bit_cast<float>(bits); }

    template <class T> static std::array<T, 3> row(const axis_rows<T>& rows, std::size_t i) {
        return {rows.axes[0][i], rows.axes[1][i], rows.axes[2][i]};
    }
    bool add_points(descent_facts& facts, std::size_t count) {
        bool plain = true;
        facts.points.reserve(count);
        for (const auto end = point_ + count; point_ < end; ++point_)
            if (rows_.singles[point_] != 0) {
                const auto [x, y, z] = row(rows_.single_points, single_++);
                facts.points.push_back({number(x), number(y), number(z)});
            } else {
                const auto [x, y, z] = row(rows_.double_points, double_++);
                facts.points.push_back({std::bit_cast<double>(x), std::bit_cast<double>(y), std::bit_cast<double>(z)});
                plain = plain && !single(facts.points.back());
            }
        return plain;
    }
    void add_face(descent_facts& facts) {
        const auto i = face_++;
        descent_face face;
        face.kind = static_cast<uint8_t>(rows_.kinds[i] & ~unsigned{ground_bit});
        face.ground = (rows_.kinds[i] & ground_bit) != 0;
        face.address = rows_.addresses[i];
        face.part = rows_.parts[i];
        face.owner = face.installed_owner = rows_.owners[i];
        if (drifted_) {
            face.installed_owner = rows_.installed[i];
            face.leaf = rows_.leaves[i];
            face.feature = rows_.features[i];
            face.drift = number(rows_.drifts[i]);
        }
        if (face.kind == KHAOZ_NAV_FACE_TRIANGLE)
            face.corners = 3;
        else if (face.kind == KHAOZ_NAV_FACE_POLYGON)
            face.corners = rows_.corner_counts[polygon_++];
        face.first = static_cast<uint32_t>(facts.corners.size());
        for (auto left = descent_facts::stored_corners(face, drifted_); left > 0; --left)
            facts.corners.push_back(rows_.corners[corner_++]);
        if (face.kind > KHAOZ_NAV_FACE_POLYGON) {
            face.first = static_cast<uint32_t>(facts.rounds.size());
            const auto at = [from = round_numbers * round_, this](std::size_t k) {
                return number(rows_.rounds[from + k]);
            };
            facts.rounds.push_back({{at(0), at(1), at(2)}, {at(3), at(4), at(5), at(6)}, at(7), at(8)});
            ++round_;
        }
        facts.faces.push_back(face);
    }
    void add_way(descent_facts& facts) {
        const auto i = way_++;
        descent_way way{rows_.first_x[i], rows_.first_z[i], rows_.widths[i], rows_.heights[i]};
        way.first_use = static_cast<uint32_t>(facts.uses.size());
        way.use_count = rows_.use_counts[i];
        way.first_fringe = facts.fringe.size();
        for (unsigned left = way.use_count; left > 0; --left, ++use_)
            facts.uses.push_back({rows_.used[use_], rows_.sets[use_]});
        const auto bits = std::span(rows_.fringe).subspan(fringe_, way.fringe_bytes());
        facts.fringe.insert(facts.fringe.end(), bits.begin(), bits.end());
        fringe_ += bits.size();
        facts.ways.push_back(way);
    }

    const record_rows& rows_;
    bool drifted_;
    std::size_t block_{}, point_{}, single_{}, double_{}, face_{}, polygon_{}, corner_{}, round_{}, way_{}, use_{},
        fringe_{};
};

descent_names read_names(byte_source& input) {
    descent_names names;
    const auto drifted = input.value<uint8_t>();
    if (drifted > 1)
        input.refuse(KHAOZ_NAV_PIECE_REASON_VALUE);
    names.drifted = drifted != 0;
    const std::size_t count = input.value<uint16_t>();
    const auto worlds = input.planes<uint16_t>(count);
    const auto locals = input.planes<uint16_t>(count);
    const auto text = [&](std::size_t bytes) {
        std::string name;
        for (const auto byte : input.take(bytes))
            name.push_back(static_cast<char>(byte));
        return name;
    };
    for (std::size_t i = 0; i < count; ++i) {
        auto world = text(worlds[i]);
        names.owners.push_back({std::move(world), text(locals[i])});
    }
    return names;
}

void write_names(byte_sink& sink, const descent_names& names) {
    sink.value(static_cast<uint8_t>(names.drifted));
    sink.value(static_cast<uint16_t>(names.owners.size()));
    std::vector<uint16_t> worlds, locals;
    for (const auto& owner : names.owners) {
        worlds.push_back(static_cast<uint16_t>(owner.world.size()));
        locals.push_back(static_cast<uint16_t>(owner.local.size()));
    }
    sink.planes(worlds);
    sink.planes(locals);
    for (const auto& owner : names.owners) {
        sink.append(std::as_bytes(std::span(owner.world)));
        sink.append(std::as_bytes(std::span(owner.local)));
    }
}

} // namespace

void write_descents(byte_sink& sink, const square_facts& facts, std::size_t body) {
    const auto& names = facts.names[body];
    unsigned chosen = 0;
    record_rows rows;
    for (std::size_t i = 0; i < facts.blocks.size(); ++i)
        if (const auto& own = facts.blocks[i].bodies[body].descents; !own.ways.empty()) {
            chosen |= 1U << i;
            rows.add(own, names.drifted);
        }
    if (chosen == 0)
        return;
    sink.value(static_cast<uint16_t>(chosen));
    write_names(sink, names);
    rows.write(sink, names.drifted);
}

void read_descents(byte_source& input, square_facts& facts) {
    const auto body = facts.names.size();
    auto& names = facts.names.emplace_back();
    if (input.done())
        return;
    const unsigned chosen = input.value<uint16_t>();
    if (chosen == 0)
        input.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
    names = read_names(input);
    record_rows rows;
    rows.read(input, static_cast<std::size_t>(std::popcount(chosen)), names.drifted);
    record_cutter cutter(rows, names.drifted);
    for (std::size_t i = 0; i < facts.blocks.size(); ++i)
        if ((chosen >> i & 1U) != 0 && !cutter.next(facts.blocks[i].bodies[body].descents))
            input.refuse(KHAOZ_NAV_PIECE_REASON_ORDER);
}

} // namespace khaoz::worlddata::nav
