#include "map_window_oracle_content.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_raw.hpp"

#include "worlddata/map/paint_clip.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/surface_scope.hpp"
#include "worlddata/map/water_polygon.hpp"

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
                                             std::pair{compared_kind::walls, "walls"},
                                             std::pair{compared_kind::links, "links"},
                                             std::pair{compared_kind::plants, "plants"},
                                             std::pair{compared_kind::seats, "seats"},
                                             std::pair{compared_kind::lights, "lights"},
                                             std::pair{compared_kind::water_bodies, "water bodies"},
                                             std::pair{compared_kind::triangles, "drawn triangles"}};
static_assert(kinds_that_must_compare.size() == static_cast<std::size_t>(compared_kind::count));

class window_geometry {
  public:
    explicit window_geometry(const space_scope& scope)
        : storage_(*std::pmr::new_delete_resource()), math_(*std::pmr::new_delete_resource()) {
        ready_ = scope_rectangle(scope, rectangle_) == exact_status::ok;
        box_ = {wide(rectangle_.minimum), wide(rectangle_.maximum)};
    }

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
        return false;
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

    bool hits_patch(const effective_surface& surface, const surface_patch_view& patch) {
        const auto frame = surface.ground.frame;
        const auto pose = pose_for(surface.pose);
        const auto rectangle = patch.rectangle;
        const auto x = patch.key.slot_x * slot_cells_per_side + rectangle.min_x;
        const auto z = patch.key.slot_z * slot_cells_per_side + rectangle.min_z;
        return hits_grid_rectangle(frame, pose_ptr(pose), {x, z, x + rectangle.width, z + rectangle.depth});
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

    bool hits_grid_rectangle(const ground_frame& frame, const resource_pose* pose, lattice_rect rectangle) {
        std::array<exact_xz, 4> corners;
        const std::array addresses{
            lattice_address{rectangle.min_x, rectangle.min_z, 1}, lattice_address{rectangle.max_x, rectangle.min_z, 1},
            lattice_address{rectangle.max_x, rectangle.max_z, 1}, lattice_address{rectangle.min_x, rectangle.max_z, 1}};
        for (std::size_t i = 0; i < corners.size(); ++i) {
            const auto value = surface_vertex(fp_, frame, pose, addresses[i]);
            const auto* point = std::get_if<exact_xz>(&value);
            if (!point)
                return false;
            corners[i] = *point;
        }
        return hits(corners);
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

bool link_hits(window_geometry& window, const map_effective_view& view, const vertical_link& link,
               std::span<const terrain_canonical_face* const> faces) {
    for (const auto& ref : link.openings) {
        const auto row = view.record(ref);
        const auto* opening = row.record ? std::get_if<horizontal_opening>(&row.record->value) : nullptr;
        if (opening && window.hits_opening(view, *opening))
            return true;
    }
    for (const auto& ref : link.portals) {
        const auto row = view.record(ref);
        const auto* portal = row.record ? std::get_if<cave_portal>(&row.record->value) : nullptr;
        if (portal && window.hits_line(view, portal->interval))
            return true;
    }
    for (const auto& ref : link.geometry_owners) {
        for (const auto* face : faces) {
            if (face->key.owner != ref.id)
                continue;
            const std::array points{horizontal(face->triangle[0]), horizontal(face->triangle[1]),
                                    horizontal(face->triangle[2])};
            if (window.hits(points))
                return true;
        }
    }
    return false;
}

auto in_window_links(window_geometry& window, const map_effective_view& view,
                     std::span<const terrain_canonical_face* const> faces) {
    std::vector<space_indexed_record> result;
    for (const auto& row : view.records) {
        const auto found = view.record(row.reference);
        const auto* link = found.record ? std::get_if<vertical_link>(&found.record->value) : nullptr;
        if (link && link_hits(window, view, *link, faces))
            result.push_back({row.reference.anchor, found.record});
    }
    return result;
}

const prefab_instance* prefab_for_record(const map_root& root, std::string_view id) {
    const auto* prefabs = root.prefabs();
    if (!prefabs)
        return nullptr;
    const auto& instances = prefabs->data().instances;
    const auto owns = [&](const prefab_instance& instance) {
        return !instance.removed && !instance.unpacked &&
               std::ranges::any_of(instance.bindings.entries, [&](const prefab_binding& binding) {
                   return !binding.removed && binding.child.kind == "Record" && binding.world_id == id;
               });
    };
    const auto at = std::ranges::find_if(instances, owns);
    return at == instances.end() ? nullptr : &*at;
}

bool touches_floor(window_geometry& window, const map_effective_view& view, const prefab_instance& owner) {
    for (const auto& read : view.reads) {
        const auto* floor = view.surface(read.key.surface_id);
        if (!floor)
            continue;
        const auto role = static_cast<surface_role>(floor->ground.role);
        if (role != surface_role::support_floor && role != surface_role::ceiling)
            continue;
        const auto matches = [&](const prefab_binding& row) {
            return !row.removed && row.child.kind == "Surface" && row.world_id == floor->ground.id;
        };
        if (std::ranges::any_of(owner.bindings.entries, matches) && window.hits_patch(*floor, read.payload->data()))
            return true;
    }
    return false;
}

bool carrier_geometry_hits(window_geometry& window, const map_effective_view& inventory, record_ref ref, bool placed) {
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
    if (const auto* ring = std::get_if<prism_domain>(&found.record->value); ring && placed) {
        const auto* row = inventory.record_witness(ref.id);
        return row && window.hits_prism(*ring, row->pose);
    }
    return false;
}

bool record_geometry_hits(window_geometry& window, const map_effective_view& inventory, const space_record_read& row,
                          const topology_record& record, bool placed) {
    if (const auto* footprint = std::get_if<space_footprint>(&record.value))
        return window.hits_footprint(inventory, *footprint);
    if (const auto* opening = std::get_if<horizontal_opening>(&record.value))
        return window.hits_opening(inventory, *opening);
    if (const auto* strip = std::get_if<wall_strip>(&record.value))
        return window.hits_strip(inventory, *strip);
    if (const auto* link = std::get_if<vertical_link>(&record.value))
        return link_hits(window, inventory, *link, {}) ||
               std::ranges::any_of(link->geometry_owners, [&](record_ref ref) {
                   return carrier_geometry_hits(window, inventory, ref, placed);
               });
    if (const auto* ring = std::get_if<prism_domain>(&record.value))
        return window.hits_prism(*ring, row.pose);
    return false;
}

bool holds_ground(const map_effective_view& view, patch_key_view key) {
    const auto* read = view.read(key);
    return read && !read->aside && read->status == surface_patch_status::present && read->payload;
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
    const auto actual = in_window_links(window, views.narrow.surfaces, views.narrow.faces);
    const auto expected = in_window_links(window, views.whole.surfaces, views.whole.faces);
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
                                               const scene_scope& scope) {
    const auto asks = [&](scene_channels channel) {
        return (static_cast<unsigned>(scope.channels) & static_cast<unsigned>(channel)) != 0;
    };
    solid_topology_check result;
    const bool walls = asks(scene_channels::terrain);
    const bool rooms = asks(scene_channels::rooms) || asks(scene_channels::water);
    if (!walls && !rooms)
        return result;
    const auto whole_context = whole.product().context().source();
    const authored_topology raw(whole_context, scope.surfaces);
    const auto narrow_view = narrow.surface_view();
    const auto whole_view = whole.surface_view();
    const auto& root = *whole.generation_owner()->lease().picture().root;
    const auto& inventory = raw.view();
    window_geometry window(scope.surfaces);
    std::ostringstream ground_errors;
    if (walls && !scope.surfaces.min_y && !scope.surfaces.max_y && !scope.surfaces.space_ids)
        require_authored_ground(ground_errors, window, raw, narrow_view, whole_view, result.ground);
    result.missing = ground_errors.str();
    for (const auto& row : inventory.records) {
        const auto found = inventory.record(row.reference);
        if (!found.record)
            continue;
        const auto& record = *found.record;
        if ((std::holds_alternative<wall_strip>(record.value) && !walls) ||
            ((std::holds_alternative<prism_domain>(record.value) ||
              std::holds_alternative<space_footprint>(record.value)) &&
             !rooms))
            continue;
        const bool in_narrow = narrow_view.record_witness(record.id) != nullptr;
        const bool in_whole = whole_view.record_witness(record.id) != nullptr;
        const bool wall = std::holds_alternative<wall_strip>(record.value);
        if (in_narrow && in_whole && !wall)
            continue;
        const auto* owner = prefab_for_record(root, record.id);
        if (!record_geometry_hits(window, inventory, row, record, owner != nullptr))
            continue;
        if (in_narrow && in_whole) {
            result.walls.push_back(row.reference);
            continue;
        }
        const bool porch_kind = std::holds_alternative<wall_strip>(record.value) ||
                                std::holds_alternative<vertical_link>(record.value) ||
                                std::holds_alternative<prism_domain>(record.value);
        if (root.version() == 9 && porch_kind && owner && !touches_floor(window, inventory, *owner) &&
            !narrow_view.record_witness(record.id) && !whole_view.record_witness(record.id)) {
            result.format9_undiscovered.push_back(std::string(record.id));
            continue;
        }
        result.missing +=
            " missing authored " + std::string(record_type_name(record.value)) + ' ' + std::string(record.id);
        result.missing += narrow_view.record_witness(record.id)  ? " whole"
                          : whole_view.record_witness(record.id) ? " narrow"
                                                                 : " narrow and whole";
        result.missing += ';';
    }
    return result;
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
    case map_kind::far_chain:
    case map_kind::paint:
    case map_kind::filled:
    case map_kind::turned:
    case map_kind::scaled:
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
    case map_kind::plants:
        declare({kind::plants, kind::walls, kind::triangles});
        break;
    case map_kind::water:
        declare({kind::water_bodies});
        break;
    case map_kind::buildings:
        declare({kind::rooms, kind::lights, kind::triangles});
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
