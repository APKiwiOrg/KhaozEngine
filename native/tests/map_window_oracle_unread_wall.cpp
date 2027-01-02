#include "map_window_oracle_unread_wall.hpp"

#include "worlddata/map/surface_patch.hpp"

#include <algorithm>
#include <span>
#include <string_view>
#include <variant>

namespace map_window_oracle {
namespace {

class floor_reference {
  public:
    explicit floor_reference(std::string_view id) : id_(id) {}

    bool operator()(const topology_record& value) const {
        return std::visit([this](const auto& record) { return names(record); }, value.value);
    }

  private:
    bool names(patch_key_view key) const { return key.surface_id == id_; }
    bool names(record_ref ref) const { return names(ref.anchor); }
    bool names(lattice_vertex vertex) const { return vertex.surface_id == id_; }
    bool names(const std::optional<record_ref>& ref) const { return ref && names(*ref); }

    template <typename T> bool names_any(std::span<const T> rows) const {
        return std::ranges::any_of(rows, [&](const auto& row) { return names(row); });
    }

    bool names(const surface_edge_ref& edge) const { return names(edge.patch) || names(edge.from) || names(edge.to); }
    bool names(const vertex_pair& pair) const { return names(pair.first) || names(pair.second); }
    bool names(const chain_vertex& vertex) const { return names(vertex.vertex); }
    bool names(const boundary_ref& boundary) const { return names(boundary.record); }
    bool names(const bound_ref& bound) const { return bound.surface_id == id_ || names(bound.opening); }

    bool names(const surface_seam& seam) const {
        return names(seam.first) || names(seam.second) || names_any(seam.pairs);
    }
    bool names(const boundary_chain& chain) const {
        return (chain.source_patch && names(*chain.source_patch)) || names_any(chain.vertices);
    }
    bool names(const wall_strip& strip) const { return names(strip.lower_chain) || names(strip.upper_chain); }
    bool names(const cave_portal& portal) const {
        return names(portal.from_space) || names(portal.to_space) || names(portal.band_bottom) ||
               names(portal.band_top) || names_any(portal.interval);
    }
    bool names(const horizontal_opening& opening) const { return names(opening.patch); }
    bool names(const vertical_link& link) const {
        return names(link.upper_space) || names(link.lower_space) || names_any(link.openings) ||
               names_any(link.portals) || names_any(link.geometry_owners);
    }
    bool names(const space_record& space) const {
        return names(space.parent) || names(space.alias_of) || names_any(space.walls) || names_any(space.portals) ||
               names_any(space.links);
    }
    bool names(const prism_domain& prism) const { return names(prism.space) || names(prism.parent); }
    bool names(const space_footprint& footprint) const {
        return names(footprint.space) || names(footprint.lattice) || names(footprint.lower) || names(footprint.upper);
    }

    std::string_view id_;
};

} // namespace

bool unread_wall_is_unreferenced(const map_effective_view& view, patch_key_view wall_patch) {
    if (view.read(wall_patch))
        return false;
    const floor_reference names_wall_floor(wall_patch.surface_id);
    return std::ranges::none_of(view.reads, [&](const space_patch_read& read) {
        return read.payload && std::ranges::any_of(read.payload->data().records, names_wall_floor);
    });
}

} // namespace map_window_oracle
