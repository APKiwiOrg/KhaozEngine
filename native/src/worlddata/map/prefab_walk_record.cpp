#include "prefab_walk_record.hpp"

#include "topology_order.hpp"

#include <variant>

namespace khaoz::worlddata::map::prefab_walk_detail {
namespace {

using role = prefab_occurrence_role;

struct record_walker {
    const walk& visit;
    prefab_path path;

    record_ref ref(std::string_view field, record_ref value, bool space = false) const {
        return visit.ref(path, field, value, space);
    }

    std::optional<record_ref> optional(std::string_view field, std::optional<record_ref> value,
                                       bool space = false) const {
        return value ? std::optional(ref(field, *value, space)) : std::nullopt;
    }

    surface_edge_ref edge(surface_edge_ref value, std::string_view patch, std::string_view from,
                          std::string_view to) const {
        return {visit.key(path, patch, value.patch), visit.vertex(path, from, value.from),
                visit.vertex(path, to, value.to)};
    }

    struct bound_paths {
        std::string_view surface;
        std::string_view opening;
    };

    bound_ref bound(bound_ref value, bound_paths paths) const {
        if (value.surface_id)
            value.surface_id = visit.text(path.field(paths.surface), "Surface", *value.surface_id, role::surface_text);
        value.opening = optional(paths.opening, value.opening);
        return value;
    }

    std::span<const record_ref> refs(std::string_view name, std::span<const record_ref> values) const {
        return visit.sorted(values, path, name, patch_wire::ref_order,
                            [&](prefab_path item, record_ref row) { return visit.ref(item, {}, row); });
    }

    std::span<const boundary_ref> boundaries(std::string_view name, std::span<const boundary_ref> values) const {
        return visit.sorted(values, path, name, patch_wire::boundary_order, [&](prefab_path item, boundary_ref row) {
            row.record = visit.ref(item, "/record", row.record);
            return row;
        });
    }

    record_payload operator()(surface_seam value) const {
        value.first = edge(value.first, "/first/patch", "/first/from", "/first/to");
        value.second = edge(value.second, "/second/patch", "/second/from", "/second/to");
        value.pairs = visit.sorted(value.pairs, path, "/pairs", patch_wire::pair_order,
                                  [&](prefab_path item, vertex_pair pair) {
                                      return vertex_pair{visit.vertex(item, "/first", pair.first),
                                                         visit.vertex(item, "/second", pair.second)};
                                  });
        return value;
    }

    record_payload operator()(boundary_chain value) const {
        if (value.source_patch)
            value.source_patch = visit.key(path, "/sourcePatch", *value.source_patch);
        value.vertices = visit.list(value.vertices, path, "/vertices", [&](prefab_path item, chain_vertex entry) {
            entry.vertex = visit.vertex(item, "/vertex", entry.vertex);
            return entry;
        });
        return value;
    }

    record_payload operator()(wall_strip value) const {
        value.lower_chain = ref("/lowerChain", value.lower_chain);
        value.upper_chain = ref("/upperChain", value.upper_chain);
        return value;
    }

    record_payload operator()(cave_portal value) const {
        value.from_space = ref("/fromSpace", value.from_space, true);
        value.to_space = ref("/toSpace", value.to_space, true);
        value.interval = visit.list(value.interval, path, "/interval",
                                    [&](prefab_path item, lattice_vertex row) { return visit.vertex(item, {}, row); });
        value.band_bottom = ref("/bandBottom", value.band_bottom);
        value.band_top = optional("/bandTop", value.band_top);
        return value;
    }

    record_payload operator()(horizontal_opening value) const {
        value.patch = visit.key(path, "/patch", value.patch);
        if (visit.edit)
            value.slot_cells = visit.edit->memory.copy(value.slot_cells);
        return value;
    }

    record_payload operator()(vertical_link value) const {
        value.upper_space = ref("/upperSpace", value.upper_space, true);
        value.lower_space = ref("/lowerSpace", value.lower_space, true);
        value.openings = refs("/openings", value.openings);
        value.portals = refs("/portals", value.portals);
        value.geometry_owners = refs("/geometryOwners", value.geometry_owners);
        return value;
    }

    record_payload operator()(space_record value) const {
        value.parent = optional("/parent", value.parent, true);
        value.alias_of = optional("/aliasOf", value.alias_of);
        value.walls = boundaries("/walls", value.walls);
        value.portals = boundaries("/portals", value.portals);
        value.links = refs("/links", value.links);
        if (visit.edit) {
            auto tags = visit.edit->memory.allocate<std::string_view>(value.domain_tags.size());
            std::ranges::transform(value.domain_tags, tags.begin(), [&](std::string_view tag) { return visit.own(tag); });
            value.domain_tags = tags;
        }
        return value;
    }

    record_payload operator()(prism_domain value) const {
        value.space = ref("/space", value.space, true);
        value.parent = ref("/parent", value.parent, true);
        const auto storey = visit.text(path.field("/storeyId"), "Storey",
                                       value.storey_id.value_or(std::string_view{}), role::surface_text);
        if (visit.edit) {
            value.storey_id = storey;
            if (value.instance_id)
                value.instance_id = visit.own(*value.instance_id);
            value.footprint = visit.edit->memory.copy(value.footprint);
        }
        return value;
    }

    record_payload operator()(space_footprint value) const {
        value.space = ref("/space", value.space, true);
        value.lattice = visit.key(path, "/lattice", value.lattice);
        value.lower = bound(value.lower, {"/lower/surfaceId", "/lower/opening"});
        value.upper = bound(value.upper, {"/upper/surfaceId", "/upper/opening"});
        if (visit.edit)
            value.slot_cells = visit.edit->memory.copy(value.slot_cells);
        return value;
    }
};

} // namespace

std::string_view walk::text(prefab_path path, std::string_view kind, std::string_view id, prefab_occurrence_role role,
                            bool space) const {
    if (edit)
        return edit->text(path, kind, id);
    emit({path, kind, id, role, {}, {}, space});
    return id;
}

patch_key_view walk::key(prefab_path path, std::string_view name, patch_key_view value) const {
    if (edit)
        value.surface_id = edit->text(path.field(name, "/surfaceId"), "Surface", value.surface_id);
    else
        emit({path.field(name, "/surfaceId"), "Surface", value.surface_id, role::patch_key, {}, value});
    return value;
}

record_ref walk::ref(prefab_path path, std::string_view name, record_ref value, bool space) const {
    const auto id_path = path.field(name, "/id");
    if (edit) {
        if (auto replacement = edit->replace_record(path, name, value))
            return *replacement;
        value.id = edit->text(id_path, "Record", value.id);
        value.anchor.surface_id = edit->text(path.field(name, "/anchor/surfaceId"), "Surface", value.anchor.surface_id);
        return value;
    }
    emit({id_path, "Record", value.id, role::record_id, value, value.anchor, space});
    emit({path.field(name, "/anchor/surfaceId"), "Surface", value.anchor.surface_id, role::record_anchor,
          value, value.anchor, space});
    return value;
}

lattice_vertex walk::vertex(prefab_path path, std::string_view name, lattice_vertex value) const {
    value.surface_id = text(path.field(name, "/surfaceId"), "Surface", value.surface_id, role::vertex);
    return value;
}

topology_record walk::record(prefab_path path, topology_record value) const {
    value.id = own(value.id);
    value.value = std::visit(record_walker{*this, path}, value.value);
    return value;
}

} // namespace khaoz::worlddata::map::prefab_walk_detail
