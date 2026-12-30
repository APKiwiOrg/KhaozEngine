#include "tile_interiors.hpp"

#include "../frame_math.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <map>
#include <optional>
#include <set>
#include <utility>

namespace khaoz::render::producers {
namespace {

namespace tiles = worlddata::tiles;

std::u16string read_text(const tiles::world_interiors& interiors, const tiles::text_range& range) {
    std::u16string text;
    if (!range.present)
        return text;
    const auto bytes = interiors.text_utf16le.subspan(range.offset_bytes, range.length_bytes);
    text.reserve(bytes.size() / 2);
    for (std::size_t i = 0; i + 1 < bytes.size(); i += 2)
        text.push_back(static_cast<char16_t>(std::uint32_t{bytes[i]} | (std::uint32_t{bytes[i + 1]} << 8U)));
    return text;
}

/// One mesh of the collection, checked once, with the samples that give a roof its highest point.
struct checked_mesh {
    std::optional<tiles::clearance_mesh> mesh;
    std::optional<tiles::clearance_samples> samples;
    std::uint32_t fault = 0;
};

checked_mesh check_mesh(const fp::FpScope& scope, const host_mesh& given, float pitch) {
    checked_mesh checked;
    if (given.indices.empty()) {
        checked.fault = KHAOZ_PRODUCERS_ROOF_NOT_GIVEN;
        return checked;
    }
    auto validated = tiles::validate_mesh(scope, {given.positions, given.indices});
    if (!validated.mesh) {
        checked.fault = KHAOZ_PRODUCERS_ROOF_REFUSED;
        return checked;
    }
    checked.mesh = std::move(validated.mesh);
    if (!(pitch >= tiles::min_sample_pitch) || !std::isfinite(pitch)) {
        checked.fault = KHAOZ_PRODUCERS_ROOF_PITCH;
        return checked;
    }
    auto sampled = tiles::sample_mesh(scope, *checked.mesh, pitch);
    if (!sampled.samples) {
        checked.fault = KHAOZ_PRODUCERS_ROOF_TOO_MANY_SAMPLES;
        return checked;
    }
    checked.samples = std::move(sampled.samples);
    return checked;
}

/// The placement of one roof, summed as Vector3.Transform of the caller's runtime sums it.
class placement {
  public:
    placement(const tiles::world_matrix& matrix, bool fused) noexcept : fused_(fused) {
        for (std::size_t row = 0; row < 4; ++row)
            for (std::size_t column = 0; column < 4; ++column)
                lanes_[row * 4 + column] = matrix.rows[row][column];
    }

    [[nodiscard]] std::array<float, 3> operator()(const tiles::vec3& local) const noexcept {
        const auto world = render::transform({local.x, local.y, local.z, 1.0F}, lanes_, fused_);
        return {world[0], world[1], world[2]};
    }

  private:
    std::array<float, 16> lanes_{};
    bool fused_;
};

bool places_finitely(const tiles::clearance_mesh& mesh, const placement& to_world) noexcept {
    return std::ranges::all_of(mesh.indices(), [&](std::int32_t index) {
        const auto world = to_world(mesh.positions()[static_cast<std::size_t>(index)]);
        return std::isfinite(world[0]) && std::isfinite(world[1]) && std::isfinite(world[2]);
    });
}

/// The window edges as the touch test takes them. An edge that only touches counts.
class window_bounds {
  public:
    window_bounds(const fp::FpScope& scope, const interior_window& window) noexcept
        : min_x_(window.min_x), min_z_(window.min_z),
          max_x_(window_edge(scope, window.min_x, window.cell_metres, window.cells)),
          max_z_(window_edge(scope, window.min_z, window.cell_metres, window.cells)) {}

    [[nodiscard]] bool touches(const tiles::tile_sides& sides) const noexcept {
        return sides.west_x <= max_x_ && sides.east_x >= min_x_ && sides.north_z <= max_z_ && sides.south_z >= min_z_;
    }

  private:
    float min_x_, min_z_, max_x_, max_z_;
};

std::uint32_t broken_reason(const tiles::interior_volume& volume) noexcept {
    if (volume.sides.west_x == volume.sides.east_x || volume.sides.north_z == volume.sides.south_z)
        return KHAOZ_PRODUCERS_ROOM_FLAT;
    return volume.ceiling_y_metres < volume.floor_y_metres ? KHAOZ_PRODUCERS_ROOM_CEILING_BELOW_FLOOR : 0;
}

khaoz_producers_interior_issue room_issue(const tiles::interior_volume& volume, std::uint32_t reason) noexcept {
    khaoz_producers_interior_issue issue{};
    issue.kind = KHAOZ_PRODUCERS_INTERIOR_ROOM_LEFT_OUT;
    issue.reason = reason;
    issue.x = volume.tiles.x;
    issue.z = volume.tiles.z;
    issue.width = volume.tiles.width;
    issue.height = volume.tiles.height;
    issue.plane = volume.lowest_plane;
    issue.top_plane = volume.top_plane;
    return issue;
}

/// Appends the archetype key of a row to the text of the plan.
khaoz_producers_text_range keep_text(std::u16string& text, const std::u16string& value) {
    const khaoz_producers_text_range range{static_cast<std::uint32_t>(text.size()),
                                           static_cast<std::uint32_t>(value.size())};
    text += value;
    return range;
}

} // namespace

roof_mesh_names name_roof_meshes(const tiles::world_interiors& interiors) {
    roof_mesh_names result;
    std::map<std::u16string, std::uint32_t> known;
    result.of_roof.reserve(interiors.roofs.size());
    for (const auto& roof : interiors.roofs) {
        const auto name = read_text(interiors, roof.mesh);
        const auto [found, added] = known.try_emplace(name, static_cast<std::uint32_t>(result.names.size()));
        if (added)
            result.names.push_back(name);
        result.of_roof.push_back(found->second);
    }
    return result;
}

bool plan_interiors(const fp::FpScope& scope, const tiles::world_interiors& interiors, const roof_mesh_names& names,
                    std::span<const host_mesh> meshes, const interior_window& window, bool fused_transforms,
                    interior_plan& plan) {
    const window_bounds bounds(scope, window);
    const float pitch = window.cell_metres / 2.0F;
    std::vector<checked_mesh> checked;
    checked.reserve(meshes.size());
    for (const auto& mesh : meshes)
        checked.push_back(check_mesh(scope, mesh, pitch));

    const auto placement_of = [&](std::size_t roof) {
        return placement(interiors.roofs[roof].local_to_world, fused_transforms);
    };
    std::vector<std::uint32_t> faults(interiors.roofs.size());
    for (std::size_t i = 0; i < faults.size(); ++i) {
        const auto& mesh = checked[names.of_roof[i]];
        faults[i] = mesh.fault;
        if (mesh.fault == 0 && mesh.mesh && !places_finitely(*mesh.mesh, placement_of(i)))
            faults[i] = KHAOZ_PRODUCERS_ROOF_NOT_FINITE;
    }

    // The encoding takes the rooms of the whole world, so a window that moves keeps its codes.
    std::vector<std::optional<float>> highest(faults.size());
    const auto highest_of = [&](std::size_t roof) {
        auto& known = highest[roof];
        if (!known) {
            const auto to_world = placement_of(roof);
            float top = -std::numeric_limits<float>::infinity();
            if (const auto& samples = checked[names.of_roof[roof]].samples)
                for (const auto& sample : samples->points)
                    top = std::max(top, to_world(sample)[1]);
            known = top;
        }
        return *known;
    };
    float lowest_floor = std::numeric_limits<float>::infinity();
    float highest_top = -std::numeric_limits<float>::infinity();
    std::vector<khaoz_producers_interior_issue> left_out;
    std::vector<char> taken(faults.size());
    for (const auto& volume : interiors.volumes) {
        if (const auto reason = broken_reason(volume); reason != 0) {
            left_out.push_back(room_issue(volume, reason));
            continue;
        }
        if (!std::isfinite(volume.floor_y_metres) || !std::isfinite(volume.ceiling_y_metres))
            return false;
        const bool touches = bounds.touches(volume.sides);
        interior_room room{volume.sides.west_x,
                           volume.sides.east_x,
                           volume.sides.north_z,
                           volume.sides.south_z,
                           volume.floor_y_metres,
                           volume.ceiling_y_metres,
                           static_cast<std::uint32_t>(plan.room_roofs.size()),
                           0};
        float top = volume.ceiling_y_metres;
        for (const auto roof : interiors.roof_references.subspan(volume.roof_offset, volume.roof_count)) {
            if (faults[roof] != 0)
                continue;
            top = std::max(top, highest_of(roof));
            if (touches) {
                plan.room_roofs.push_back(roof);
                taken[roof] = 1;
                ++room.roof_count;
            }
        }
        lowest_floor = std::min(lowest_floor, volume.floor_y_metres);
        highest_top = std::max(highest_top, top);
        if (touches)
            plan.rooms.push_back(room);
    }
    if (lowest_floor == std::numeric_limits<float>::infinity())
        lowest_floor = highest_top = 0.0F;

    // InteriorEncoding.For.
    if (!std::isfinite(lowest_floor) || !std::isfinite(highest_top) || highest_top < lowest_floor)
        return false;
    const double range = static_cast<double>(highest_top) - static_cast<double>(lowest_floor);
    plan.encoding = {lowest_floor, range <= 655.35 ? 0.01F : static_cast<float>(range / 65534.0)};
    if (!(plan.encoding.step_y > 0.0F) || !std::isfinite(plan.encoding.step_y) ||
        !std::isfinite(plan.encoding.base_y + 65535.0F * plan.encoding.step_y))
        return false;

    for (const auto& wall : interiors.unsafe_walls) {
        if (!bounds.touches(wall.sides))
            continue;
        khaoz_producers_interior_issue issue{};
        issue.kind = wall.reason == tiles::unsafe_wall_reason::DiagonalWall ? KHAOZ_PRODUCERS_INTERIOR_DIAGONAL_WALL
                                                                            : KHAOZ_PRODUCERS_INTERIOR_WALL_INNER_EDGE;
        issue.object_id = wall.object_id;
        issue.x = wall.tile.x;
        issue.z = wall.tile.z;
        issue.plane = wall.tile.plane;
        issue.archetype = keep_text(plan.text, read_text(interiors, wall.archetype_key));
        plan.issues.push_back(issue);
    }
    // One line for each archetype id, and the window is tested first so that a distant roof hides no near one.
    std::set<std::pair<bool, std::u16string>> reported;
    for (std::size_t i = 0; i < faults.size(); ++i) {
        const auto& roof = interiors.roofs[i];
        if (faults[i] == 0 || !bounds.touches(roof.sides) ||
            !reported.emplace(roof.archetype_id.present, read_text(interiors, roof.archetype_id)).second)
            continue;
        khaoz_producers_interior_issue issue{};
        issue.kind = KHAOZ_PRODUCERS_INTERIOR_ROOF_MESH;
        issue.reason = faults[i];
        issue.object_id = roof.object_id;
        issue.x = roof.anchor_tile.x;
        issue.z = roof.anchor_tile.z;
        issue.plane = roof.anchor_tile.plane;
        issue.archetype = keep_text(plan.text, read_text(interiors, roof.archetype_key));
        issue.mesh = names.of_roof[i];
        plan.issues.push_back(issue);
    }
    if (plan.encoding.step_y > 0.01F) {
        khaoz_producers_interior_issue issue{};
        issue.kind = KHAOZ_PRODUCERS_INTERIOR_STEP;
        issue.lowest = lowest_floor;
        issue.highest = highest_top;
        plan.issues.push_back(issue);
    }
    plan.issues.insert(plan.issues.end(), left_out.begin(), left_out.end());

    plan.roofs.resize(faults.size());
    for (std::size_t i = 0; i < faults.size(); ++i) {
        const auto& mesh = checked[names.of_roof[i]].mesh;
        if (taken[i] == 0 || !mesh)
            continue;
        const auto to_world = placement_of(i);
        plan.roofs[i].reserve(mesh->triangle_count());
        for (std::size_t triangle = 0; triangle < mesh->triangle_count(); ++triangle) {
            const auto corners = mesh->triangle(triangle);
            plan.roofs[i].push_back({to_world(corners[0]), to_world(corners[1]), to_world(corners[2])});
        }
    }
    return true;
}

} // namespace khaoz::render::producers
