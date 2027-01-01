#include "folder_check_types.hpp"

#include <span>
#include <tuple>
#include <type_traits>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::check {
namespace {

/// Each type is taken apart into all its members, so that one with a new member does not compile before somebody
/// compares it here.
class typed_values {
  public:
    template <typename... Values> typed_values& all(const Values&... values) {
        (put(values), ...);
        return *this;
    }
    /// Rows whose order says nothing, because a save sorts them.
    template <typename Rows> typed_values& unordered(const Rows& rows) {
        add_unordered(values_, rows, [](const auto& row) { return typed_values().all(row).values_; });
        return *this;
    }
    [[nodiscard]] fact_values take() { return std::move(values_); }

    void put(std::string_view text) { values_.add(text); }
    template <typename Number>
        requires std::is_arithmetic_v<Number>
    void put(Number number) {
        values_.add(number);
    }
    template <typename Enum>
        requires std::is_enum_v<Enum>
    void put(Enum value) {
        values_.add(static_cast<std::underlying_type_t<Enum>>(value));
    }
    template <typename Value> void put(const std::optional<Value>& value) {
        values_.add(value.has_value());
        if (value)
            put(*value);
    }
    template <typename Row> void put(const std::vector<Row>& rows) { put(std::span(rows)); }
    template <typename Row> void put(std::span<const Row> rows) {
        values_.add(rows.size());
        for (const auto& row : rows)
            put(row);
    }

    /// The packed arrays of a patch.
    template <typename Row>
        requires std::has_unique_object_representations_v<Row>
    typed_values& bytes(std::span<const Row> rows) {
        const void* data = rows.data();
        put(std::string_view(static_cast<const char*>(data), rows.size_bytes()));
        return *this;
    }
    void put(const digest256& digest) { bytes(std::span<const std::byte>(digest)); }
    void put(patch_key_view key) { values_.add(key); }
    void put(const lattice_unit& unit) {
        const auto& [numerator, denominator] = unit;
        all(numerator, denominator);
    }
    void put(const record_ref& record) {
        const auto& [id, anchor] = record;
        all(id, anchor);
    }
    void put(const lattice_frame& frame) {
        const auto& [cell_unit, height_unit, rows] = frame;
        all(cell_unit, height_unit, rows);
    }
    void put(const water_domain& domain) {
        const auto& [frame, rects, rings] = domain;
        all(frame, rects, rings);
    }

    void put(const surface_patch& patch) { put(patch.data()); }
    void put(const surface_patch_view& patch) {
        const auto& [key, rectangle, heights, cells, presence, corners, edges, records] = patch;
        const auto& [min_x, min_z, width, depth] = rectangle;
        all(key, min_x, min_z, width, depth).bytes(heights).bytes(cells).bytes(presence);
        unordered(corners).unordered(edges).unordered(records);
    }
    void put(const corner_dependency& corner) {
        const auto& [x, z, owner, address] = corner;
        all(x, z, owner, address);
    }
    void put(const edge_subdivision& subdivision) {
        const auto& [x, z, edge, segments] = subdivision;
        all(x, z, edge, segments);
    }
    void put(const topology_record& record) {
        const auto& [id, value] = record;
        all(id, value.index());
        std::visit([this](const auto& kind) { put(kind); }, value);
    }
    void put(const lattice_vertex& vertex) {
        const auto& [surface, address] = vertex;
        all(surface, address);
    }
    void put(const surface_edge_ref& edge) {
        const auto& [patch, from, to] = edge;
        all(patch, from, to);
    }
    void put(const vertex_pair& pair) {
        const auto& [first, second] = pair;
        all(first, second);
    }
    void put(const surface_seam& seam) {
        const auto& [first, second, pairs] = seam;
        all(first, second).unordered(pairs);
    }
    void put(const chain_vertex& point) {
        const auto& [vertex, height] = point;
        all(vertex, height);
    }
    void put(const boundary_chain& chain) {
        const auto& [kind, source, vertices] = chain;
        all(kind, source, vertices);
    }
    void put(const wall_strip& strip) {
        const auto& [lower, upper, facing, material] = strip;
        all(lower, upper, facing, material);
    }
    void put(const cave_portal& portal) {
        const auto& [from, to, interval, bottom, top] = portal;
        all(from, to, interval, bottom, top);
    }
    void put(const horizontal_opening& opening) {
        const auto& [patch, cells] = opening;
        all(patch).bytes(cells);
    }
    void put(const vertical_link& link) {
        const auto& [upper, lower, openings, portals, owners] = link;
        all(upper, lower).unordered(openings).unordered(portals).unordered(owners);
    }
    void put(const boundary_ref& boundary) {
        const auto& [record, side] = boundary;
        all(record, side);
    }
    void put(const space_record& space) {
        const auto& [kind, parent, alias, tags, walls, portals, links] = space;
        all(kind, parent, alias).unordered(tags).unordered(walls).unordered(portals).unordered(links);
    }
    void put(const bound_ref& bound) {
        const auto& [kind, surface, opening] = bound;
        all(kind, surface, opening);
    }
    void put(const space_footprint& outline) {
        const auto& [space, lattice, cells, lower, upper] = outline;
        all(space, lattice, lower, upper).bytes(cells);
    }
    void put(const prism_domain& prism) {
        const auto& [space, parent, instance, storey, footprint, lower, upper] = prism;
        all(space, parent, instance, storey, footprint, lower, upper);
    }

    void put(const prefab_vector& vector) {
        const auto& [x, y, z] = vector;
        all(x, y, z);
    }
    void put(const prefab_transform& transform) {
        const auto& [position, yaw, scale] = transform;
        all(position, yaw, scale);
    }
    void put(const effective_transform& pose) {
        const auto& [x, y, z, yaw, scale] = pose;
        all(x, y, z, yaw, scale);
    }
    void put(const prefab_child_key& key) {
        const auto& [kind, name] = key;
        all(kind, name);
    }
    void put(const prefab_reference& reference) {
        const auto& [scope, kind, id] = reference;
        all(scope, kind, id);
    }
    void put(const prefab_reference_slot& slot) {
        const auto& [path, target] = slot;
        all(path, target);
    }

    void put(const prefab_binding& binding) {
        const auto& [child, world_id, numeric_id, removed] = binding;
        all(child, world_id, numeric_id, removed);
    }
    void put(const prefab_binding_transfer& transfer) {
        const auto& [instance, binding, retired] = transfer;
        all(instance, binding, retired);
    }
    void put(const prefab_instance& instance) {
        const auto& [id, resource, sha256, transform, parent_space, bindings, overrides, removed, unpacked] = instance;
        const auto& [entries] = bindings;
        all(id, resource, sha256, transform, parent_space, removed, unpacked).unordered(entries).unordered(overrides);
    }
    void put(const prefab_override& change) {
        const auto& [child, value] = change;
        all(child, value.index());
        std::visit([this](const auto& kind) { put(kind); }, value);
    }
    void put(const prefab_remove_override& change) {
        const auto& [previous] = change;
        put(previous != nullptr);
        if (previous)
            put(*previous);
    }
    void put(const prefab_replace_override& change) {
        const auto& [value] = change;
        put(*value);
    }
    void put(const prefab_add_override& change) {
        const auto& [value] = change;
        put(*value);
    }
    void put(const prefab_placement_override& change) {
        const auto& [transform, asset, tags] = change;
        all(transform, asset, tags);
    }
    void put(const prefab_child& child) {
        const auto& [key, value, local_transform, references, payload_kind] = child;
        // A child that says one kind and has the key of another gets that of its key.
        static_cast<void>(payload_kind);
        all(key, value.index(), local_transform).unordered(references);
        std::visit([this](const auto& kind) { put(kind); }, value);
    }

    void put(const prefab_placement_binding& binding) {
        const auto& [kind, surface, space, reference_y, search_below, search_above] = binding;
        all(kind, surface, space, reference_y, search_below, search_above);
    }
    void put(const prefab_placement& placement) {
        const auto& [id, kind, x, z, y, yaw, scale, tags, binding, numeric_id, asset, display_name] = placement;
        all(id, kind, x, z, y, yaw, scale, tags, binding, numeric_id, asset, display_name);
    }
    void put(const prefab_frame& frame) {
        const auto& [cell_unit, height_unit, rows, datum] = frame;
        all(cell_unit, height_unit, rows, datum);
    }
    void put(const prefab_indoor_span& span) {
        const auto& [id, parent, lower, upper, tags] = span;
        all(id, parent, lower, upper, tags);
    }
    void put(const prefab_surface& surface) {
        const auto& [id, frame, role, presence, paint_target, indoor_span, sha256, paint_priority] = surface;
        all(id, frame, role, presence, paint_target, indoor_span, sha256, paint_priority);
    }
    void put(const prefab_surface_child& child) {
        const auto& [surface, patches] = child;
        all(surface).unordered(patches);
    }
    void put(const prefab_record_child& child) {
        const auto& [envelope, anchor] = child;
        all(envelope, anchor);
    }
    void put(const prefab_medium_child& child) { put(static_cast<const water_block&>(*child.water).media().front()); }
    void put(const prefab_water_child& child) { put(static_cast<const water_block&>(*child.water).bodies().front()); }

    void put(const prefab_roof_link& link) {
        const auto& [id, roof, rooms, groups, above_y] = link;
        all(id, roof, above_y).unordered(rooms).unordered(groups);
    }
    void put(const prefab_roof_group& group) {
        const auto& [id, rooms] = group;
        all(id).unordered(rooms);
    }
    void put(const prefab_shadow_exclusion& exclusion) {
        const auto& [kind, radius, min, max, margin] = exclusion;
        all(kind, radius, min, max, margin);
    }
    void put(const prefab_light& light) {
        const auto& [version, id, owner, position, colour, intensity, radius, casts_shadows, exclusion] = light;
        all(version, id, owner, position, colour, intensity, radius, casts_shadows, exclusion);
    }
    void put(const prefab_marker_binding& binding) {
        const auto& [kind, id, reference_y, search_below, search_above] = binding;
        all(kind, id, reference_y, search_below, search_above);
    }
    void put(const prefab_marker& marker) {
        const auto& [version, id, name, position, yaw, role, enabled, tags, height_mode, binding, archetype] = marker;
        all(version, id, name, position, yaw, role, enabled, tags, height_mode, binding, archetype);
    }
    void put(const prefab_storey& storey) {
        const auto& [version, id, name, instance] = storey;
        all(version, id, name, instance);
    }

    void put(const water_medium& medium) {
        const auto& [key, wade_speed_scale] = medium;
        all(key, water_number(wade_speed_scale));
    }
    void put(const water_rect& rect) {
        const auto& [min_x, min_z, max_x, max_z] = rect;
        all(min_x, min_z, max_x, max_z);
    }
    void put(const lattice_address& address) {
        const auto& [x, z, denominator] = address;
        all(x, z, denominator);
    }
    void put(const water_body& body) {
        const auto& [id, surface_y, medium, material, domain, covers, display_name] = body;
        all(id, water_number(surface_y), medium, material, display_name, domain, covers);
    }

    void put(const foliage::binding& binding) {
        const auto& [kind, id, reference_y, search_below, search_above] = binding;
        all(kind, id, reference_y, search_below, search_above);
    }
    void put(const foliage::owner_ref& owner) {
        const auto& [scope, kind, id] = owner;
        all(scope, kind, id);
    }
    void put(const foliage::rect& rect) {
        const auto& [min_x, min_z, max_x, max_z] = rect;
        all(min_x, min_z, max_x, max_z);
    }
    void put(const foliage::model& model) {
        const auto& [asset, weight] = model;
        all(asset, weight);
    }
    void put(const foliage::material& material) {
        const auto& [id, resource, kind] = material;
        all(id, resource, kind);
    }
    void put(const foliage::compatibility_ordinal& row) {
        const auto& [surface, ordinal] = row;
        all(surface, ordinal);
    }
    void put(const foliage::rule& rule) {
        const auto& [id, asset, tag, kind, footprint] = rule;
        all(id, asset, tag, kind, footprint);
    }
    void put(const foliage::mask& mask) {
        const auto& [id, owner, support, kind, footprint] = mask;
        all(id, owner, support, kind, footprint);
    }
    void put(const foliage::owner_support& row) {
        const auto& [owner, support] = row;
        all(owner, support);
    }
    void put(const foliage::layer& layer) {
        const auto& [id, support, origin_x, origin_z, cell_size, width, depth, direction, seed, spacing, scale_min,
                     scale_max, root_offset, models, allowed_materials, materials, sampling, exclude_indoors,
                     exclude_solid_objects, door_clearance, edge_fade, ordinals, rules, masks, owners, chunks,
                     densities, stored_chunks, number] = layer;
        // Each of these has facts of its own.
        static_cast<void>(std::tie(masks, owners, chunks, densities, stored_chunks, number));
        const auto& [policy, version, boundary_height] = sampling;
        all(id, support, origin_x, origin_z, cell_size, width, depth, direction, seed, spacing, scale_min, scale_max,
            root_offset, policy, version, boundary_height, exclude_indoors, exclude_solid_objects, door_clearance,
            edge_fade, models, allowed_materials, materials, ordinals, rules);
    }

  private:
    fact_values values_;
};

template <typename Row> fact_values taken(const Row& row) { return typed_values().all(row).take(); }

} // namespace

fact_values values_of(const prefab_instance& row) { return taken(row); }
fact_values values_of(const prefab_binding_transfer& row) { return taken(row); }
fact_values values_of(const prefab_roof_link& row) { return taken(row); }
fact_values values_of(const prefab_roof_group& row) { return taken(row); }
fact_values values_of(const prefab_light& row) { return taken(row); }
fact_values values_of(const prefab_marker& row) { return taken(row); }
fact_values values_of(const prefab_reference& row) { return taken(row); }
fact_values values_of(const prefab_storey& row) { return taken(row); }
fact_values values_of(const effective_transform& pose) { return taken(pose); }
fact_values values_of(const surface_patch_view& patch) { return taken(patch); }
fact_values values_of(const topology_record& row) { return taken(row); }
fact_values values_of(const water_medium& row) { return taken(row); }
fact_values values_of(const water_body& row) { return taken(row); }
fact_values values_of(const foliage::layer& row) { return taken(row); }
fact_values values_of(const foliage::mask& row) { return taken(row); }
fact_values values_of(const foliage::owner_support& row) { return taken(row); }

} // namespace khaoz::worlddata::map::check
