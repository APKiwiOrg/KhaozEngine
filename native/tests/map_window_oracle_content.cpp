#include "map_window_oracle_content.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_unread_wall.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/surface_scope.hpp"
#include "worlddata/map/water_polygon.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <memory_resource>
#include <set>
#include <sstream>
#include <utility>
#include <vector>

namespace map_window_oracle {
namespace {

constexpr std::array kinds_that_must_compare{std::pair{compared_kind::rooms, "rooms"},
                                             std::pair{compared_kind::roofs, "roofs"},
                                             std::pair{compared_kind::walls, "walls"},
                                             std::pair{compared_kind::links, "links"},
                                             std::pair{compared_kind::plants, "plants"},
                                             std::pair{compared_kind::seats, "seats"},
                                             std::pair{compared_kind::lights, "lights"},
                                             std::pair{compared_kind::markers, "markers"},
                                             std::pair{compared_kind::water_bodies, "water bodies"},
                                             std::pair{compared_kind::still_paint, "paint floors"},
                                             std::pair{compared_kind::moved_paint, "moved paint floors"},
                                             std::pair{compared_kind::triangles, "drawn triangles"}};
static_assert(kinds_that_must_compare.size() == static_cast<std::size_t>(compared_kind::count));

class window_geometry {
  public:
    explicit window_geometry(const space_scope& scope)
        : storage_(*std::pmr::new_delete_resource()), math_(*std::pmr::new_delete_resource()) {
        ready_ = scope_rectangle(scope, rectangle_) == exact_status::ok;
        box_ = {wide(rectangle_.minimum), wide(rectangle_.maximum)};
    }

    explicit window_geometry(membership_rect box)
        : storage_(*std::pmr::new_delete_resource()), math_(*std::pmr::new_delete_resource()),
          box_{wide(box.minimum), wide(box.maximum)}, rectangle_(box), ready_(true) {}

    bool hits(std::span<const exact_xz> polygon) {
        if (!ready_ || polygon.empty())
            return false;
        std::vector<wide_xz> points;
        points.reserve(polygon.size());
        for (const auto point : polygon)
            points.push_back(wide(point));
        if (!water_geometry::clip_to_rect(storage_, points, box_).empty())
            return true;
        for (std::size_t i = 0; i < points.size(); ++i)
            if (segment_hits(points[i], points[(i + 1) % points.size()]))
                return true;
        return points.size() >= 3 && water_geometry::ring_contains(points, box_.minimum);
    }

    bool hits_line(const map_effective_view& view, std::span<const lattice_vertex> line) {
        std::vector<exact_xz> points;
        points.reserve(line.size());
        for (const auto& vertex : line) {
            const auto point = placed_vertex(view, vertex);
            if (!point)
                return false;
            points.push_back(*point);
        }
        return hits_polyline(points);
    }

    bool hits_opening(const map_effective_view& view, const horizontal_opening& opening) {
        return hits_cells(view, opening.patch, opening.slot_cells);
    }

    bool hits_seam(const map_effective_view& view, const surface_seam& seam) {
        const std::array first{seam.first.from, seam.first.to};
        const std::array second{seam.second.from, seam.second.to};
        return hits_line(view, first) || hits_line(view, second);
    }

    bool hits_footprint(const map_effective_view& view, const space_footprint& footprint) {
        return hits_cells(view, footprint.lattice, footprint.slot_cells);
    }

    std::vector<std::int32_t> ground_cells(const effective_surface& floor, const surface_patch_view& patch) {
        std::vector<std::int32_t> result;
        if (!hits_patch(floor, patch))
            return result;
        const auto width = static_cast<std::size_t>(patch.rectangle.width);
        for (std::size_t at = 0; at < patch.cells.size(); ++at) {
            if ((patch.presence[at / 64] & (std::uint64_t{1} << (at % 64))) == 0 ||
                legacy_ground_fallback(floor.ground, patch.cells[at]))
                continue;
            const auto x = patch.rectangle.min_x + static_cast<std::int32_t>(at % width);
            const auto z = patch.rectangle.min_z + static_cast<std::int32_t>(at / width);
            const auto slot = z * static_cast<std::int32_t>(slot_cells_per_side) + x;
            const auto cell = authored_cell(fp_, floor, patch.key, slot);
            if (const auto* points = std::get_if<cell_polygon>(&cell); points && hits_area(*points))
                result.push_back(slot);
        }
        return result;
    }

    bool hits_chain(const map_effective_view& view, record_ref ref) { return hits_polyline(chain_points(view, ref)); }

    bool hits_strip(const map_effective_view& view, const wall_strip& strip) {
        const auto lower = chain_points(view, strip.lower_chain);
        const auto upper = chain_points(view, strip.upper_chain);
        if (hits_polyline(lower) || hits_polyline(upper))
            return true;
        if (lower.size() != upper.size())
            return false;
        for (std::size_t i = 1; i < lower.size(); ++i) {
            const std::array face{lower[i - 1], lower[i], upper[i], upper[i - 1]};
            if (hits(face))
                return true;
        }
        return false;
    }

    std::optional<wall_ground> ground_at(const map_effective_view& view, const topology_record& record) {
        real_line line;
        if (const auto* link = std::get_if<vertical_link>(&record.value)) {
            auto found = wall_ground::none;
            for (const auto list : carriers_of(*link))
                for (const auto ref : list) {
                    const auto carrier = view.record(ref);
                    const auto at = carrier.record && !std::holds_alternative<vertical_link>(carrier.record->value)
                                        ? ground_at(view, *carrier.record)
                                        : std::nullopt;
                    if (!at)
                        return std::nullopt;
                    found = std::max(found, *at);
                }
            return found;
        }
        if (const auto* strip = std::get_if<wall_strip>(&record.value)) {
            if (!add(view, strip->lower_chain, line) || !add(view, strip->upper_chain, line))
                return std::nullopt;
        } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
            for (const auto& corner : portal->interval)
                if (!add(view, corner, line))
                    return std::nullopt;
        } else if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
            for (const auto& corner : chain->vertices)
                if (!add(view, corner.vertex, line))
                    return std::nullopt;
        } else {
            return std::nullopt;
        }
        return ground_at(view, line);
    }

    bool hits_patch(const effective_surface& surface, const surface_patch_view& patch) {
        const auto pose = pose_for(surface.pose);
        return hits_grid_rectangle(surface.ground.frame, pose_ptr(pose), patch_rectangle_at(patch));
    }

    bool hits_prism(const prism_domain& ring, const std::optional<space_pose>& placement) {
        const ground_frame frame{ring.footprint.frame, 0};
        const auto pose = pose_for(placement);
        for (const auto& rectangle : ring.footprint.rects)
            if (hits_grid_rectangle(frame, pose_ptr(pose),
                                    {rectangle.min_x, rectangle.min_z, rectangle.max_x, rectangle.max_z}))
                return true;
        for (const auto& boundary : ring.footprint.rings) {
            std::vector<exact_xz> points;
            for (const auto& corner : boundary) {
                const auto value = surface_vertex(fp_, frame, pose_ptr(pose), corner);
                const auto* point = std::get_if<exact_xz>(&value);
                if (!point) {
                    points.clear();
                    break;
                }
                points.push_back(*point);
            }
            if (hits(points))
                return true;
        }
        return false;
    }

  private:
    static lattice_rect patch_rectangle_at(const surface_patch_view& patch) {
        const auto rectangle = patch.rectangle;
        const auto x = patch.key.slot_x * slot_cells_per_side + rectangle.min_x;
        const auto z = patch.key.slot_z * slot_cells_per_side + rectangle.min_z;
        return {x, z, x + rectangle.width, z + rectangle.depth};
    }

    bool hits_cells(const map_effective_view& view, patch_key_view key, std::span<const std::int32_t> cells) {
        const auto* floor = view.surface(key.surface_id);
        if (!floor)
            return false;
        for (const auto cell : cells) {
            const auto polygon = authored_cell(fp_, *floor, key, cell);
            if (const auto* points = std::get_if<cell_polygon>(&polygon); points && hits(*points))
                return true;
        }
        return false;
    }

    bool hits_area(std::span<const exact_xz> polygon) {
        if (!ready_)
            return false;
        const auto bounds = polygon_extent(polygon);
        if (rectangle_.minimum.x >= bounds.maximum.x || bounds.minimum.x >= rectangle_.maximum.x ||
            rectangle_.minimum.z >= bounds.maximum.z || bounds.minimum.z >= rectangle_.maximum.z)
            return false;
        if (rectangle_.covers(bounds))
            return true;
        std::vector<wide_xz> points;
        points.reserve(polygon.size());
        for (const auto point : polygon)
            points.push_back(wide(point));
        const auto cut = water_geometry::clip_to_rect(storage_, points, box_);
        return water_geometry::signed_area(storage_, cut).sign() != 0;
    }

    std::optional<exact_xz> placed_vertex(const map_effective_view& view, const lattice_vertex& vertex) {
        const auto* floor = view.surface(vertex.surface_id);
        if (!floor)
            return std::nullopt;
        const auto pose = pose_for(floor->pose);
        const auto value = surface_vertex(fp_, floor->ground.frame, pose_ptr(pose), vertex.address);
        const auto* point = std::get_if<exact_xz>(&value);
        return point ? std::optional(*point) : std::nullopt;
    }

    struct real_line {
        std::vector<exact_xz> points;
        std::set<std::string_view> floors;
    };

    bool add(const map_effective_view& view, const lattice_vertex& corner, real_line& line) {
        const auto point = placed_vertex(view, corner);
        if (!point)
            return false;
        line.points.push_back(*point);
        line.floors.insert(corner.surface_id);
        return true;
    }

    bool add(const map_effective_view& view, record_ref reference, real_line& line) {
        const auto found = view.record(reference);
        const auto* chain = found.record ? std::get_if<boundary_chain>(&found.record->value) : nullptr;
        return chain && std::ranges::all_of(chain->vertices,
                                            [&](const chain_vertex& corner) { return add(view, corner.vertex, line); });
    }

    std::optional<wall_ground> ground_at(const map_effective_view& view, const real_line& line) {
        if (line.points.size() < 2)
            return std::nullopt;
        window_geometry box(polygon_extent(line.points));
        auto found = wall_ground::none;
        for (const auto& read : view.reads) {
            const auto* surface = view.surface(read.key.surface_id);
            if (!surface || !read.payload)
                return std::nullopt;
            if (static_cast<surface_role>(surface->ground.role) == surface_role::paint_override)
                continue;
            const auto patch = read.payload->data();
            const auto pose = pose_for(surface->pose);
            const auto corners = grid_rectangle(surface->ground.frame, pose_ptr(pose), patch_rectangle_at(patch));
            if (!corners)
                return std::nullopt;
            if (!box.hits(*corners))
                continue;
            const auto width = static_cast<std::size_t>(patch.rectangle.width);
            for (std::size_t at = 0; at < patch.cells.size(); ++at) {
                if ((patch.presence[at / 64] & (std::uint64_t{1} << (at % 64))) == 0)
                    continue;
                const auto x = patch.rectangle.min_x + static_cast<std::int32_t>(at % width);
                const auto z = patch.rectangle.min_z + static_cast<std::int32_t>(at / width);
                const auto polygon =
                    authored_cell(fp_, *surface, patch.key, z * static_cast<std::int32_t>(slot_cells_per_side) + x);
                const auto* cell = std::get_if<cell_polygon>(&polygon);
                if (!cell)
                    return std::nullopt;
                if (!box.hits(*cell))
                    continue;
                if (line.floors.contains(read.key.surface_id))
                    return wall_ground::floor_of_its_lines;
                found = wall_ground::other_floor;
                break;
            }
        }
        return found;
    }

    std::vector<exact_xz> chain_points(const map_effective_view& view, record_ref reference) {
        const auto found = view.record(reference);
        const auto* chain = found.record ? std::get_if<boundary_chain>(&found.record->value) : nullptr;
        if (!chain)
            return {};
        std::vector<exact_xz> points;
        points.reserve(chain->vertices.size());
        for (const auto& vertex : chain->vertices) {
            const auto point = placed_vertex(view, vertex.vertex);
            if (!point)
                return {};
            points.push_back(*point);
        }
        return points;
    }

    bool hits_polyline(std::span<const exact_xz> points) {
        for (std::size_t i = 1; i < points.size(); ++i)
            if (segment_hits(wide(points[i - 1]), wide(points[i])))
                return true;
        return false;
    }

    std::optional<std::array<exact_xz, 4>> grid_rectangle(const ground_frame& frame, const resource_pose* pose,
                                                          lattice_rect rectangle) {
        std::array<exact_xz, 4> corners;
        const std::array addresses{
            lattice_address{rectangle.min_x, rectangle.min_z, 1}, lattice_address{rectangle.max_x, rectangle.min_z, 1},
            lattice_address{rectangle.max_x, rectangle.max_z, 1}, lattice_address{rectangle.min_x, rectangle.max_z, 1}};
        for (std::size_t i = 0; i < corners.size(); ++i) {
            const auto value = surface_vertex(fp_, frame, pose, addresses[i]);
            const auto* point = std::get_if<exact_xz>(&value);
            if (!point)
                return std::nullopt;
            corners[i] = *point;
        }
        return corners;
    }

    bool hits_grid_rectangle(const ground_frame& frame, const resource_pose* pose, lattice_rect rectangle) {
        const auto corners = grid_rectangle(frame, pose, rectangle);
        return corners && hits(*corners);
    }

    static wide_xz wide(exact_xz point) { return {wide_rational::from(point.x), wide_rational::from(point.z)}; }

    bool segment_hits(wide_xz a, wide_xz b) {
        if (!ready_)
            return false;
        wide_rational first;
        auto last = storage_.from_double(1);
        const auto interval = [&](wide_rational start, wide_rational end, wide_rational low, wide_rational high) {
            const auto delta = math_.subtract(end, start);
            if (delta.sign() == 0)
                return math_.compare(low, start) <= 0 && math_.compare(start, high) <= 0;
            auto left = math_.divide(math_.subtract(low, start), delta);
            auto right = math_.divide(math_.subtract(high, start), delta);
            if (delta.sign() < 0)
                std::swap(left, right);
            if (math_.compare(left, first) > 0)
                first = left;
            if (math_.compare(right, last) < 0)
                last = right;
            return math_.compare(first, last) <= 0;
        };
        return interval(a.x, b.x, box_.minimum.x, box_.maximum.x) && interval(a.z, b.z, box_.minimum.z, box_.maximum.z);
    }

    const khaoz::fp::FpScope fp_;
    water_exact_storage storage_;
    paint::arithmetic math_;
    water_geometry::bounds box_;
    membership_rect rectangle_{};
    bool ready_ = false;
};

bool carrier_geometry_hits(window_geometry& window, const map_effective_view& inventory, record_ref ref);

bool link_hits(window_geometry& window, const map_effective_view& view, const vertical_link& link) {
    for (const auto list : carriers_of(link))
        if (std::ranges::any_of(list, [&](record_ref ref) { return carrier_geometry_hits(window, view, ref); }))
            return true;
    return false;
}

auto in_window_links(window_geometry& window, const map_effective_view& view) {
    std::vector<space_indexed_record> result;
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference);
        const auto* link = found.record ? std::get_if<vertical_link>(&found.record->value) : nullptr;
        if (link && link_hits(window, view, *link))
            result.push_back({row.reference.anchor, found.record});
    }
    return result;
}

bool carrier_geometry_hits(window_geometry& window, const map_effective_view& inventory, record_ref ref) {
    const auto found = inventory.record(ref);
    if (!found.record)
        return false;
    if (const auto* wall = std::get_if<wall_strip>(&found.record->value))
        return window.hits_strip(inventory, *wall);
    if (const auto* opening = std::get_if<horizontal_opening>(&found.record->value))
        return window.hits_opening(inventory, *opening);
    if (const auto* portal = std::get_if<cave_portal>(&found.record->value))
        return window.hits_line(inventory, portal->interval);
    if (std::holds_alternative<boundary_chain>(found.record->value))
        return window.hits_chain(inventory, ref);
    if (const auto* seam = std::get_if<surface_seam>(&found.record->value))
        return window.hits_seam(inventory, *seam);
    if (const auto* ring = std::get_if<prism_domain>(&found.record->value)) {
        const auto* row = inventory.record_witness(ref.id);
        return row && window.hits_prism(*ring, row->pose);
    }
    return false;
}

bool record_geometry_hits(window_geometry& window, const map_effective_view& inventory, const space_record_read& row,
                          const topology_record& record) {
    if (const auto* footprint = std::get_if<space_footprint>(&record.value))
        return window.hits_footprint(inventory, *footprint);
    if (const auto* opening = std::get_if<horizontal_opening>(&record.value))
        return window.hits_opening(inventory, *opening);
    if (const auto* strip = std::get_if<wall_strip>(&record.value))
        return window.hits_strip(inventory, *strip);
    if (const auto* link = std::get_if<vertical_link>(&record.value))
        return link_hits(window, inventory, *link);
    if (const auto* ring = std::get_if<prism_domain>(&record.value))
        return window.hits_prism(*ring, row.pose);
    return false;
}

bool holds_ground(const map_effective_view& view, patch_key_view key) {
    const auto* read = view.read(key);
    return read && !read->aside && read->status == surface_patch_status::present && read->payload;
}

bool in_height_range(const effective_surface& floor, const surface_patch_view& patch, const space_scope& query) {
    if (!query.min_y && !query.max_y)
        return true;
    if (patch.heights.empty())
        return false;
    const auto levels = std::ranges::minmax(patch.heights);
    const khaoz::fp::FpScope fp;
    const auto transform = pose_for(floor.pose);
    const auto height = [&](std::int32_t units) -> std::optional<exact_value> {
        exact_value local, metres;
        if (exact_value::make(units, 1, local) != exact_status::ok ||
            frame_metres(floor.ground.frame, local, metres) != exact_status::ok)
            return std::nullopt;
        if (!transform)
            return metres;
        const auto world = transform->point(fp, {{}, metres, {}});
        if (const auto* point = std::get_if<exact_point>(&world))
            return point->y;
        return std::nullopt;
    };
    const auto low = height(levels.min);
    const auto high = height(levels.max);
    if (!low || !high)
        return false;
    exact_value bound;
    if (query.min_y && exact_value::from_single(*query.min_y, bound) == exact_status::ok && *high < bound)
        return false;
    if (query.max_y && exact_value::from_single(*query.max_y, bound) == exact_status::ok && *low > bound)
        return false;
    return true;
}

bool in_requested_space(const effective_surface& floor, const surface_patch_view& patch,
                        const map_effective_view& inventory) {
    if (!inventory.scope.space_ids)
        return true;
    const auto spaces = *inventory.scope.space_ids;
    const auto asks = [&](std::string_view id) { return std::ranges::find(spaces, id) != spaces.end(); };
    if (floor.indoor && asks(floor.indoor->parent_space.id))
        return true;
    for (const auto& row : patch.records) {
        if (std::holds_alternative<space_record>(row.value) && asks(row.id))
            return true;
        if (const auto* footprint = std::get_if<space_footprint>(&row.value); footprint && asks(footprint->space.id))
            return true;
        if (const auto* prism = std::get_if<prism_domain>(&row.value);
            prism && (asks(prism->space.id) || asks(prism->parent.id)))
            return true;
        if (const auto* portal = std::get_if<cave_portal>(&row.value);
            portal && (asks(portal->from_space.id) || asks(portal->to_space.id)))
            return true;
        if (const auto* link = std::get_if<vertical_link>(&row.value);
            link && (asks(link->upper_space.id) || asks(link->lower_space.id)))
            return true;
    }
    for (const auto& reading : inventory.records) {
        const auto row = inventory.record(reading.reference);
        const auto* footprint = row.record ? std::get_if<space_footprint>(&row.record->value) : nullptr;
        if (footprint && footprint->lattice == patch.key && asks(footprint->space.id))
            return true;
    }
    return false;
}

void require_authored_ground(std::ostringstream& errors, window_geometry& window, const authored_topology& raw,
                             const map_effective_view& narrow, const map_effective_view& whole,
                             std::vector<ground_cell_faces>& required) {
    const auto& inventory = raw.view();
    for (const auto& row : inventory.reads) {
        const auto* floor = inventory.surface(row.key.surface_id);
        if (!floor)
            continue;
        const auto role = static_cast<surface_role>(floor->ground.role);
        if (role == surface_role::paint_override ||
            std::ranges::find(inventory.scope.roles, role) == inventory.scope.roles.end())
            continue;
        const auto patch = row.payload->data();
        if (!in_height_range(*floor, patch, inventory.scope) || !in_requested_space(*floor, patch, inventory))
            continue;
        const auto cells = window.ground_cells(*floor, patch);
        if (cells.empty())
            continue;
        const auto in_narrow = holds_ground(narrow, row.key);
        const auto in_whole = holds_ground(whole, row.key);
        if (!in_narrow || !in_whole) {
            errors << " missing authored ground " << row.key.surface_id << '/' << row.key.slot_x << '/'
                   << row.key.slot_z
                   << (in_narrow  ? " whole"
                       : in_whole ? " narrow"
                                  : " narrow and whole")
                   << ';';
            continue;
        }
        for (const auto cell : cells) {
            const auto count = count_acquired_cell_faces(floor->ground, patch, cell);
            if (const auto* faces = std::get_if<std::int64_t>(&count))
                required.push_back({row.key, cell, *faces});
            else
                errors << " authored ground cell counts refused for " << row.key.surface_id << '/' << row.key.slot_x
                       << '/' << row.key.slot_z << " cell=" << cell << ';';
        }
    }
}

} // namespace

bool window_contains(const membership_rect& window, float x, float z) {
    exact_xz point;
    return exact_value::from_single(x, point.x) == exact_status::ok &&
           exact_value::from_single(z, point.z) == exact_status::ok && window.contains(point);
}

std::size_t compared_walls(std::span<const terrain_canonical_face* const> faces, const space_scope& scope) {
    window_geometry window(scope);
    std::set<std::string_view> walls;
    for (const auto* face : faces) {
        if (face->role != terrain_face_role::wall || walls.contains(face->key.owner))
            continue;
        const std::array points{horizontal(face->triangle[0]), horizontal(face->triangle[1]),
                                horizontal(face->triangle[2])};
        if (window.hits(points))
            walls.insert(face->key.owner);
    }
    return walls.size();
}

std::optional<std::string> compare_visible_links(const paired_link_views& views, const space_scope& scope,
                                                 compared_content& compared) {
    window_geometry window(scope);
    const auto actual = in_window_links(window, views.narrow);
    const auto expected = in_window_links(window, views.whole);
    std::size_t index = 0;
    for (; index < actual.size() && index < expected.size(); ++index) {
        const auto& left = actual[index];
        const auto& right = expected[index];
        const auto a = surface_record_digest(left.anchor, *left.record);
        const auto b = surface_record_digest(right.anchor, *right.record);
        const auto* first = std::get_if<khaoz::worlddata::digest256>(&a);
        const auto* second = std::get_if<khaoz::worlddata::digest256>(&b);
        if (!first || !second || *first != *second)
            return "different visible link " + std::string(right.record->id);
        ++compared[compared_kind::links];
    }
    if (index != actual.size() || index != expected.size())
        return "visible link missing on one side";
    return std::nullopt;
}

solid_topology_check compare_authored_topology(const scoped_scene& narrow, const scoped_scene& whole,
                                               const window_case& request) {
    const auto& scope = request.scope;
    const auto asks = [&](scene_channels channel) {
        return (static_cast<unsigned>(scope.channels) & static_cast<unsigned>(channel)) != 0;
    };
    solid_topology_check result;
    const bool draws_terrain = asks(scene_channels::terrain);
    if (!draws_terrain && !asks(scene_channels::rooms) && !asks(scene_channels::water))
        return result;
    const auto whole_context = whole.product().context().source();
    const authored_topology raw(whole_context, scope.surfaces);
    const auto narrow_view = narrow.surface_view();
    const auto whole_view = whole.surface_view();
    const auto& inventory = raw.view();
    window_geometry window(scope.surfaces);
    const auto& own_floors = whole.generation().lease().picture().surfaces;
    std::ostringstream ground_errors;
    if (draws_terrain)
        require_authored_ground(ground_errors, window, raw, narrow_view, whole_view, result.ground);
    result.missing = ground_errors.str();
    for (const auto& row : inventory.records) {
        const auto found = inventory.record(row.reference);
        if (!found.record)
            continue;
        const auto& record = *found.record;
        const auto* ground = inventory.surface(row.reference.anchor.surface_id);
        const auto* patch = inventory.read(row.reference.anchor);
        if (ground && patch) {
            const auto selected_role = static_cast<surface_role>(ground->ground.role);
            const auto roles = scope.surfaces.roles;
            if (std::ranges::find(roles, selected_role) == roles.end() ||
                !in_height_range(*ground, patch->payload->data(), scope.surfaces) ||
                !in_requested_space(*ground, patch->payload->data(), inventory))
                continue;
        }

        const bool in_narrow = narrow_view.record_witness(record.id) != nullptr;
        const bool in_whole = whole_view.record_witness(record.id) != nullptr;
        const bool wall = std::holds_alternative<wall_strip>(record.value);
        if (in_narrow && in_whole && (!draws_terrain || !wall))
            continue;
        if (!record_geometry_hits(window, inventory, row, record))
            continue;
        if (in_narrow && in_whole) {
            result.walls.push_back(row.reference);
            continue;
        }
        const bool solid = wall || std::holds_alternative<vertical_link>(record.value);
        const bool of_the_map = std::ranges::any_of(
            own_floors, [&](const map_surface& floor) { return floor.row->id == row.reference.anchor.surface_id; });
        if (request.allow_unread_wall && solid && of_the_map && !in_narrow && !in_whole && !result.unread_wall &&
            unread_wall_is_unreferenced(narrow_view, row.reference.anchor)) {
            const auto stands = window.ground_at(inventory, record);
            if (stands == wall_ground::other_floor || (wall && stands == wall_ground::none)) {
                result.unread_wall = row.reference;
                result.unread_wall_ground = *stands;
                continue;
            }
        }
        result.missing +=
            " missing authored " + std::string(record_type_name(record.value)) + ' ' + std::string(record.id);
        result.missing += in_narrow ? " whole" : in_whole ? " narrow" : " narrow and whole";
        if (solid && !of_the_map)
            result.missing += of_a_placed_building;
        result.missing += ';';
    }
    return result;
}

std::optional<wall_ground> ground_at_record(const map_effective_view& whole_map, std::string_view id) {
    const auto row = std::ranges::find(whole_map.records, id, [](const auto& held) { return held.reference.id; });
    if (row == whole_map.records.end())
        return std::nullopt;
    const auto found = whole_map.record(row->reference);
    return found.record ? window_geometry(whole_map.scope).ground_at(whole_map, *found.record) : std::nullopt;
}

void add_compared(compared_content& total, const compared_content& next) {
    for (const auto& [kind, name] : kinds_that_must_compare)
        total[kind] += next[kind];
}

void report_compared(std::string_view name, const compared_content& counts, bool require_all) {
    std::ostringstream text;
    text << name << " compared";
    for (const auto& [kind, label] : kinds_that_must_compare) {
        text << " " << label << '=' << counts[kind];
        if (require_all)
            CHECK_MESSAGE(counts[kind] > 0, (std::string("No ") + label + " compared inside any window"));
    }
    MESSAGE(text.str());
}

void report_family(map_kind family, const compared_content& counts, bool require_present) {
    using kind = compared_kind;
    std::array<bool, static_cast<std::size_t>(kind::count)> possible{};
    const auto declare = [&](std::initializer_list<kind> kinds) {
        for (const auto kind : kinds)
            possible[static_cast<std::size_t>(kind)] = true;
    };
    switch (family) {
    case map_kind::grid:
        declare({kind::still_paint, kind::triangles});
        break;
    case map_kind::scaled:
        declare({kind::moved_paint, kind::triangles});
        break;
    case map_kind::far_chain:
    case map_kind::paint:
    case map_kind::filled:
    case map_kind::turned:
    case map_kind::cancelled:
        declare({kind::triangles});
        break;
    case map_kind::far_wall:
    case map_kind::far_strip:
        declare({kind::walls, kind::triangles});
        break;
    case map_kind::seat:
        declare({kind::seats});
        break;
    case map_kind::far_ring:
        declare({kind::rooms});
        break;
    case map_kind::portal_link:
        declare({kind::links, kind::triangles});
        break;
    case map_kind::crossed_floors:
        declare({kind::walls, kind::links});
        break;
    case map_kind::plants:
        declare({kind::plants, kind::walls, kind::triangles});
        break;
    case map_kind::water:
        declare({kind::water_bodies});
        break;
    case map_kind::buildings:
        declare({kind::rooms, kind::roofs, kind::lights, kind::markers, kind::triangles});
        break;
    case map_kind::split_ceiling:
        declare({kind::triangles});
        break;
    case map_kind::count:
        return;
    }
    const auto name = kind_name(family);
    std::ostringstream message;
    message << name << " does not exercise";
    for (const auto& [kind, label] : kinds_that_must_compare) {
        if (!possible[static_cast<std::size_t>(kind)])
            message << ' ' << label;
        else if (require_present)
            CHECK_MESSAGE(counts[kind] > 0, (std::string(name) + " did not compare " + label + " inside its windows"));
    }
    MESSAGE(message.str());
    report_compared(name, counts);
    if (require_present) {
        constexpr std::size_t wall_probes = 5;
        if (family == map_kind::far_wall || family == map_kind::far_strip || family == map_kind::plants)
            CHECK_MESSAGE(counts[kind::walls] >= wall_probes,
                          (std::string(name) + " needs a wall comparison at each physical crossing"));
        if (family == map_kind::portal_link)
            CHECK_MESSAGE(counts[kind::links] >= wall_probes,
                          (std::string(name) + " needs link comparisons at the portal and opening"));
    }
}

} // namespace map_window_oracle
