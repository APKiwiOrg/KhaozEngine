#include "prefab_walk_record.hpp"

#include "topology_order.hpp"

#include <variant>

namespace khaoz::worlddata::map::prefab_walk_detail {
namespace {

using role = prefab_occurrence_role;

struct edge_fields {
    std::string_view patch;
    std::string_view from;
    std::string_view to;
};

void edge(const walk& visit, prefab_path path, const surface_edge_ref& value, edge_fields fields) {
    visit.key(path, fields.patch, value.patch);
    visit.vertex(path, fields.from, value.from);
    visit.vertex(path, fields.to, value.to);
}

struct bound_fields {
    std::string_view surface;
    std::string_view opening;
};

void bound(const walk& visit, prefab_path path, const bound_ref& value, bound_fields fields) {
    if (value.surface_id)
        visit.text(path.field(fields.surface), "Surface", *value.surface_id, role::surface_text);
    if (value.opening)
        visit.ref(path, fields.opening, *value.opening);
}

void refs(const walk& visit, prefab_path path, std::string_view list, std::span<const record_ref> values) {
    ordered(values, path, list, patch_wire::ref_order,
            [&](prefab_path item, record_ref entry) { visit.ref(item, {}, entry); });
}

void boundaries(const walk& visit, prefab_path path, std::string_view list, std::span<const boundary_ref> values) {
    ordered(values, path, list, patch_wire::boundary_order,
            [&](prefab_path item, const boundary_ref& entry) { visit.ref(item, "/record", entry.record); });
}

struct record_walker {
    const walk& visit;
    prefab_path path;

    void operator()(const surface_seam& value) const {
        edge(visit, path, value.first, {"/first/patch", "/first/from", "/first/to"});
        edge(visit, path, value.second, {"/second/patch", "/second/from", "/second/to"});
        ordered(value.pairs, path, "/pairs", patch_wire::pair_order, [&](prefab_path item, const vertex_pair& pair) {
            visit.vertex(item, "/first", pair.first);
            visit.vertex(item, "/second", pair.second);
        });
    }

    void operator()(const boundary_chain& value) const {
        if (value.source_patch)
            visit.key(path, "/sourcePatch", *value.source_patch);
        in_order(value.vertices, path, "/vertices",
                 [&](prefab_path item, const chain_vertex& entry) { visit.vertex(item, "/vertex", entry.vertex); });
    }

    void operator()(const wall_strip& value) const {
        visit.ref(path, "/lowerChain", value.lower_chain);
        visit.ref(path, "/upperChain", value.upper_chain);
    }

    void operator()(const cave_portal& value) const {
        visit.ref(path, "/fromSpace", value.from_space, true);
        visit.ref(path, "/toSpace", value.to_space, true);
        in_order(value.interval, path, "/interval",
                 [&](prefab_path item, const lattice_vertex& entry) { visit.vertex(item, {}, entry); });
        visit.ref(path, "/bandBottom", value.band_bottom);
        if (value.band_top)
            visit.ref(path, "/bandTop", *value.band_top);
    }

    void operator()(const horizontal_opening& value) const { visit.key(path, "/patch", value.patch); }

    void operator()(const vertical_link& value) const {
        visit.ref(path, "/upperSpace", value.upper_space, true);
        visit.ref(path, "/lowerSpace", value.lower_space, true);
        refs(visit, path, "/openings", value.openings);
        refs(visit, path, "/portals", value.portals);
        refs(visit, path, "/geometryOwners", value.geometry_owners);
    }

    void operator()(const space_record& value) const {
        if (value.parent)
            visit.ref(path, "/parent", *value.parent, true);
        if (value.alias_of)
            visit.ref(path, "/aliasOf", *value.alias_of);
        boundaries(visit, path, "/walls", value.walls);
        boundaries(visit, path, "/portals", value.portals);
        refs(visit, path, "/links", value.links);
    }

    void operator()(const prism_domain& value) const {
        visit.ref(path, "/space", value.space, true);
        visit.ref(path, "/parent", value.parent, true);
        visit.text(path.field("/storeyId"), "Storey", value.storey_id.value_or(std::string_view{}), role::surface_text);
    }

    void operator()(const space_footprint& value) const {
        visit.ref(path, "/space", value.space, true);
        visit.key(path, "/lattice", value.lattice);
        bound(visit, path, value.lower, {"/lower/surfaceId", "/lower/opening"});
        bound(visit, path, value.upper, {"/upper/surfaceId", "/upper/opening"});
    }
};

} // namespace

void walk::text(prefab_path path, std::string_view kind, std::string_view id, prefab_occurrence_role role,
                bool space) const {
    emit({path, kind, id, role, {}, {}, space});
}

void walk::key(prefab_path path, std::string_view name, patch_key_view value) const {
    emit({path.field(name, "/surfaceId"), "Surface", value.surface_id, role::patch_key, {}, value});
}

void walk::ref(prefab_path path, std::string_view name, record_ref value, bool space) const {
    emit({path.field(name, "/id"), "Record", value.id, role::record_id, value, value.anchor, space});
    emit({path.field(name, "/anchor/surfaceId"), "Surface", value.anchor.surface_id, role::record_anchor, value,
          value.anchor, space});
}

void walk::vertex(prefab_path path, std::string_view name, const lattice_vertex& value) const {
    text(path.field(name, "/surfaceId"), "Surface", value.surface_id, role::vertex);
}

void walk::record(prefab_path path, const topology_record& value) const {
    std::visit(record_walker{*this, path}, value.value);
}

} // namespace khaoz::worlddata::map::prefab_walk_detail
