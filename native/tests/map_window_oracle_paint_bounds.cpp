#include "map_window_oracle_paint_bounds.hpp"

#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/resource_pose.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <optional>
#include <ranges>
#include <span>
#include <string_view>
#include <type_traits>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

struct horizontal_box {
    double minimum_x = std::numeric_limits<double>::infinity();
    double minimum_z = std::numeric_limits<double>::infinity();
    double maximum_x = -std::numeric_limits<double>::infinity();
    double maximum_z = -std::numeric_limits<double>::infinity();

    void add(double x, double z) {
        minimum_x = std::min(minimum_x, x);
        minimum_z = std::min(minimum_z, z);
        maximum_x = std::max(maximum_x, x);
        maximum_z = std::max(maximum_z, z);
    }

    bool outside(const space_scope& scope) const {
        if (minimum_x > maximum_x)
            return false;
        const double x = scope.frame.x * 128.0;
        const double z = scope.frame.z * 128.0;
        return maximum_x < x + scope.minimum.x || minimum_x > x + scope.maximum.x || maximum_z < z + scope.minimum.z ||
               minimum_z > z + scope.maximum.z;
    }
};

effective_transform as_transform(const std::optional<space_pose>& source) {
    return source ? effective_transform{source->x, source->y, source->z, source->yaw_radians, source->scale}
                  : effective_transform{0, 0, 0, 0, 1};
}

struct record_site {
    patch_key_view anchor;
    const topology_record* record;
};

class geometry {
  public:
    explicit geometry(const scoped_scene& scene) : scene_(scene), input_(scene.product().context().source()) {
        for (const auto& row : input_.patches) {
            const auto patch = row.patch->data();
            for (const auto& record : patch.records)
                records_.push_back({patch.key, &record});
        }
    }

    bool include_surface(std::string_view id) {
        const auto* source = surface(id);
        if (!source)
            return false;
        for (const auto& row : input_.patches) {
            const auto patch = row.patch->data();
            if (patch.key.surface_id != id)
                continue;
            const auto x = patch.key.slot_x * slot_cells_per_side + patch.rectangle.min_x;
            const auto z = patch.key.slot_z * slot_cells_per_side + patch.rectangle.min_z;
            if (!rectangle(source->ground.frame, as_transform(source->pose),
                           {x, z, x + patch.rectangle.width, z + patch.rectangle.depth}))
                return false;
        }
        return true;
    }

    bool include_placement(std::string_view id) {
        const auto& placements = scene_.product().seating().placements;
        const auto found = std::ranges::find(placements, id, &effective_resolved_placement::id);
        if (found == placements.end())
            return false;
        const auto& graph = scene_.generation().assets().graph();
        const auto* asset = graph.find_asset(found->asset.value_or(""));
        if (!asset)
            return false;
        const auto& value = found->presentation;
        const effective_transform pose{value.position.x, value.position.y, value.position.z, value.yaw_radians,
                                       value.scale};
        const auto add_bounds = [&](const asset_bounds& bound) {
            const auto unit = asset->source_units_to_metres;
            for (double x : {bound.minimum[0], bound.maximum[0]})
                for (double z : {bound.minimum[2], bound.maximum[2]})
                    point(x * unit, z * unit, pose);
        };
        add_bounds(asset->render_bounds);
        if (asset->lod_bounds)
            add_bounds(*asset->lod_bounds);
        if (asset->light_bounds)
            add_bounds(*asset->light_bounds);
        for (const auto* shape_id : {&asset->collision_resource_id, &asset->selection_resource_id}) {
            if (!*shape_id)
                continue;
            const auto* payload = graph.find_resource(**shape_id);
            if (!payload)
                return false;
            const auto reach = read_scene_shape_reach(payload->payload());
            const auto* local_radius = std::get_if<double>(&reach);
            if (!local_radius)
                return false;
            const auto radius = *local_radius * asset->source_units_to_metres * pose.scale;
            extent_.add(pose.x - radius, pose.z - radius);
            extent_.add(pose.x + radius, pose.z + radius);
        }
        return true;
    }

    bool include_record(std::string_view id) {
        const auto pos = std::ranges::find_if(records_, [&](const auto& row) { return row.record->id == id; });
        return pos != records_.end() &&
               std::visit([&](const auto& row) { return named_geometry(row, *pos); }, pos->record->value);
    }

    bool include_annotation(scene_dependency_key key) {
        if (key.kind == "Light") {
            for (const auto& light : scene_.product().annotations().lights)
                if (light.value.id == key.id) {
                    const auto x = light.point.x.to_double(fp_);
                    const auto z = light.point.z.to_double(fp_);
                    const auto radius = light.value.radius;
                    extent_.add(x - radius, z - radius);
                    extent_.add(x + radius, z + radius);
                    return true;
                }
            return false;
        }
        if (key.kind == "Marker") {
            for (const auto& marker : scene_.product().markers().markers)
                if (marker.value->id == key.id) {
                    extent_.add(marker.point.x.to_double(fp_), marker.point.z.to_double(fp_));
                    return true;
                }
            return false;
        }
        return key.kind == "Storey" || key.kind == "RoofGroup" || key.kind == "RoofLink";
    }

    bool include_unpacked(std::string_view id) {
        if (!include_surface(id))
            return false;
        std::vector<std::string_view> linked;
        for (const auto& row : records_)
            if (row.anchor.surface_id == id ||
                std::visit([&](const auto& value) { return names_surface(value, id); }, row.record->value))
                linked.push_back(row.record->id);
        for (const auto& row : records_)
            if (const auto* wall = std::get_if<wall_strip>(&row.record->value);
                wall && (std::ranges::find(linked, wall->lower_chain.id) != linked.end() ||
                         std::ranges::find(linked, wall->upper_chain.id) != linked.end()))
                linked.push_back(row.record->id);
        return std::ranges::all_of(linked, [&](auto record) { return include_record(record); });
    }

    bool outside(const space_scope& scope) const { return extent_.outside(scope); }

  private:
    const effective_surface* surface(std::string_view id) const {
        const auto at = std::ranges::find_if(input_.surfaces, [&](const auto& row) { return row.ground.id == id; });
        return at == input_.surfaces.end() ? nullptr : &*at;
    }

    void point(double x, double z, const effective_transform& pose) {
        const auto [sine, cosine] = yaw_sin_cos(fp_, pose.yaw_radians);
        extent_.add(pose.x + (x * cosine + z * sine) * pose.scale, pose.z + (z * cosine - x * sine) * pose.scale);
    }

    bool point(const ground_frame& frame, lattice_address address, const effective_transform& pose) {
        exact_xz local{};
        if (frame_world(frame, address, local) != exact_status::ok)
            return false;
        point(local.x.to_double(fp_), local.z.to_double(fp_), pose);
        return true;
    }

    bool vertex(const lattice_vertex& v) {
        const auto* sheet = surface(v.surface_id);
        return sheet && point(sheet->ground.frame, v.address, as_transform(sheet->pose));
    }

    bool rectangle(const ground_frame& frame, const effective_transform& pose, lattice_rect bounds) {
        for (const auto x : {bounds.min_x, bounds.max_x})
            for (const auto z : {bounds.min_z, bounds.max_z})
                if (!point(frame, {x, z, 1}, pose))
                    return false;
        return true;
    }

    bool cells(patch_key_view key, std::span<const std::int32_t> slots) {
        const auto* sheet = surface(key.surface_id);
        if (!sheet)
            return false;
        const auto pose = as_transform(sheet->pose);
        for (const auto slot : slots) {
            const auto x = key.slot_x * slot_cells_per_side + slot % slot_cells_per_side;
            const auto z = key.slot_z * slot_cells_per_side + slot / slot_cells_per_side;
            if (!rectangle(sheet->ground.frame, pose, {x, z, x + 1, z + 1}))
                return false;
        }
        return true;
    }

    template <typename Geometry> bool named_geometry(const Geometry&, const record_site&) { return false; }

    bool named_geometry(const surface_seam& seam, const record_site&) {
        return vertex(seam.first.from) && vertex(seam.first.to) && vertex(seam.second.from) && vertex(seam.second.to) &&
               std::ranges::all_of(seam.pairs,
                                   [&](const auto& pair) { return vertex(pair.first) && vertex(pair.second); });
    }

    bool named_geometry(const boundary_chain& chain, const record_site&) {
        return std::ranges::all_of(chain.vertices, [&](const auto& corner) { return vertex(corner.vertex); });
    }

    bool include_chain(record_ref name) {
        const auto pos = std::ranges::find_if(
            records_, [&](const auto& row) { return row.record->id == name.id && row.anchor == name.anchor; });
        const auto* chain = pos == records_.end() ? nullptr : std::get_if<boundary_chain>(&pos->record->value);
        return chain && named_geometry(*chain, *pos);
    }

    bool named_geometry(const wall_strip& row, const record_site&) {
        return include_chain(row.lower_chain) && include_chain(row.upper_chain);
    }

    bool named_geometry(const cave_portal& row, const record_site&) {
        return std::ranges::all_of(row.interval, [&](const auto& corner) { return vertex(corner); }) &&
               include_chain(row.band_bottom) && (!row.band_top || include_chain(*row.band_top));
    }

    bool named_geometry(const horizontal_opening& row, const record_site&) { return cells(row.patch, row.slot_cells); }
    bool named_geometry(const space_footprint& row, const record_site&) { return cells(row.lattice, row.slot_cells); }

    bool named_geometry(const prism_domain& row, const record_site& site) {
        const auto at = std::ranges::find(input_.record_poses, site.record->id, &effective_record_pose::id);
        const auto pose = as_transform(at == input_.record_poses.end() ? std::nullopt : std::optional(at->pose));
        const ground_frame frame{row.footprint.frame, 0};
        for (const auto& bounds : row.footprint.rects)
            if (!rectangle(frame, pose, {bounds.min_x, bounds.min_z, bounds.max_x, bounds.max_z}))
                return false;
        for (const auto& ring : row.footprint.rings)
            for (const auto& corner : ring)
                if (!point(frame, corner, pose))
                    return false;
        return true;
    }

    bool named_geometry(const space_record&, const record_site&) { return true; }
    bool named_geometry(const vertical_link&, const record_site&) { return true; }

    template <typename Record> static bool names_surface(const Record&, std::string_view) { return false; }
    static bool names_surface(const surface_seam& row, std::string_view id) {
        return row.first.patch.surface_id == id || row.second.patch.surface_id == id;
    }
    static bool names_surface(const boundary_chain& row, std::string_view id) {
        return (row.source_patch && row.source_patch->surface_id == id) ||
               std::ranges::any_of(row.vertices, [&](const auto& corner) { return corner.vertex.surface_id == id; });
    }
    static bool names_surface(const cave_portal& row, std::string_view id) {
        return std::ranges::find(row.interval, id, &lattice_vertex::surface_id) != row.interval.end();
    }
    static bool names_surface(const horizontal_opening& row, std::string_view id) { return row.patch.surface_id == id; }
    static bool names_surface(const space_footprint& row, std::string_view id) {
        return row.lattice.surface_id == id || row.lower.surface_id == id || row.upper.surface_id == id;
    }

    const scoped_scene& scene_;
    const effective_source_input input_;
    const khaoz::fp::FpScope fp_;
    horizontal_box extent_;
    std::vector<record_site> records_;
};

} // namespace

paint_owner_kind outside_paint_owner(const scoped_scene& whole, std::string_view paint, const space_scope& scope) {
    const auto* prefabs = whole.generation().lease().picture().root->prefabs();
    const auto& contents = whole.generation().contents();
    const auto source = contents.rows.find({"Surface", paint});
    const auto owns_surface = [&](const prefab_instance& instance) {
        if (source == contents.rows.end() || !source->second.owner)
            return false;
        const auto owner = contents.owners.find(*source->second.owner);
        return owner != contents.owners.end() && owner->second.instance == &instance;
    };
    if (prefabs == nullptr)
        return paint_owner_kind::unknown;
    for (const auto& instance : prefabs->data().instances) {
        const auto paint_binding = std::ranges::find_if(instance.bindings.entries, [&](const auto& binding) {
            return !binding.removed && binding.child.kind == "Surface" && binding.world_id == paint;
        });
        if (paint_binding == instance.bindings.entries.end() && !owns_surface(instance))
            continue;
        geometry shape(whole);
        if (instance.unpacked)
            return shape.include_unpacked(paint) && shape.outside(scope) ? paint_owner_kind::unpacked
                                                                         : paint_owner_kind::unknown;
        if (instance.removed)
            return paint_owner_kind::unknown;
        const auto owner = std::ranges::find_if(contents.owners, [&](const auto& row) {
            return row.second.instance && row.second.instance->id == instance.id;
        });
        if (owner == contents.owners.end() || !shape.include_surface(paint))
            return paint_owner_kind::unknown;
        for (const auto& key : owner->second.resources) {
            if (key.kind == "Surface"     ? !shape.include_surface(key.id)
                : key.kind == "Placement" ? !shape.include_placement(key.id)
                : key.kind == "Record"    ? !shape.include_record(key.id)
                                          : !shape.include_annotation(key))
                return paint_owner_kind::unknown;
        }
        return shape.outside(scope) ? paint_owner_kind::building : paint_owner_kind::unknown;
    }
    return paint_owner_kind::unknown;
}

} // namespace map_window_oracle
