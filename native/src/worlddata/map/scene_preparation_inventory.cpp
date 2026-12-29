#include "scene_preparation_inventory.hpp"

#include "effective_product.hpp"
#include "membership_byte_sizes.hpp"
#include "scene_foliage_acquire.hpp"
#include "scene_witness.hpp"
#include "scoped_scene.hpp"

#include <type_traits>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint64_t surface_row = 192;
constexpr std::uint64_t patch_row = 56;
constexpr std::uint64_t read_row = 64;
constexpr std::uint64_t transform_row = 96;
constexpr std::uint64_t child_row = 160;
constexpr std::uint64_t witness_row = 64;

std::uint64_t surfaces_bytes(std::span<const effective_surface> surfaces) noexcept {
    auto bytes = surface_row * surfaces.size();
    for (const auto& surface : surfaces)
        if (surface.indoor)
            bytes += membership_byte_sizes::id * surface.indoor->domain_tags.size();
    return bytes;
}

std::uint64_t domain_bytes(const water_domain& domain) noexcept {
    auto bytes = 32U * domain.rects.size() + 16U * domain.rings.size();
    for (const auto ring : domain.rings)
        bytes += membership_byte_sizes::lattice_address * ring.size();
    return bytes;
}

std::uint64_t records_bytes(std::span<const topology_record> records) noexcept {
    std::uint64_t bytes = 0;
    for (const auto& record : records) {
        bytes += 256;
        bytes += std::visit(
            []<typename Row>(const Row& row) -> std::uint64_t {
                if constexpr (std::is_same_v<Row, surface_seam>)
                    return 64U * row.pairs.size();
                else if constexpr (std::is_same_v<Row, boundary_chain>)
                    return 40U * row.vertices.size();
                else if constexpr (std::is_same_v<Row, cave_portal>)
                    return 32U * row.interval.size();
                else if constexpr (std::is_same_v<Row, space_footprint> || std::is_same_v<Row, horizontal_opening>)
                    return 4U * row.slot_cells.size();
                else if constexpr (std::is_same_v<Row, vertical_link>)
                    return 48U * (row.openings.size() + row.portals.size() + row.geometry_owners.size());
                else if constexpr (std::is_same_v<Row, space_record>)
                    return 16U * row.domain_tags.size() + 56U * (row.walls.size() + row.portals.size()) +
                           48U * row.links.size();
                else if constexpr (std::is_same_v<Row, prism_domain>)
                    return domain_bytes(row.footprint);
                else
                    return 0;
            },
            record.value);
    }
    return bytes;
}

std::uint64_t product_rows(const effective_product& product) noexcept {
    const auto& seats = product.seating();
    const auto& annotations = product.annotations();
    const auto& roof = product.building_intent();
    const auto& markers = product.markers();
    auto bytes = 128U * seats.placements.size() + 256U * seats.supports.size() + 192U * seats.requests.size() +
                 192U * annotations.lights.size() + 160U * markers.intent.size() + 80U * markers.markers.size() +
                 192U * markers.supports.size() + 48U * roof.roofs.size() + 160U * roof.links.size() +
                 48U * roof.groups.size() + 56U * roof.storeys.size();
    for (const auto& row : seats.placements)
        bytes += 16U * row.tags.size();
    for (const auto& row : markers.intent)
        bytes += 16U * row.tags.size();
    for (const auto& row : roof.links)
        bytes += 48U * (row.rooms.size() + row.groups.size());
    for (const auto& row : roof.groups)
        bytes += 48U * row.rooms.size();
    if (annotations.water) {
        const auto& water = *annotations.water;
        bytes += 32U * water.media.size() + 128U * water.bodies.size() + 48U * water.corners.size();
        for (const auto& row : water.corners)
            bytes += membership_byte_sizes::exact_point * row.points.size();
    }
    return bytes;
}

std::uint64_t remapped_patch_bytes(const surface_patch_view& patch) noexcept {
    return 4U * patch.heights.size() + 8U * (patch.cells.size() + patch.presence.size()) +
           56U * patch.corner_dependencies.size() + 16U * patch.edge_subdivisions.size() + records_bytes(patch.records);
}

} // namespace

std::uint64_t scene_context_workspace(const effective_enumeration& enumeration) noexcept {
    return 512U + child_row * enumeration.children.size() + transform_row * enumeration.transforms.size() +
           surface_row *
               enumeration.authored.geometry.selected_surfaces.value_or(std::span<const root_surface* const>{}).size();
}

std::uint64_t scene_product_workspace(const effective_source_input& source) noexcept {
    auto bytes = 512U + surfaces_bytes(source.surfaces) + patch_row * source.patches.size();
    for (const auto& row : source.patches)
        bytes += 128U * row.patch->data().records.size();
    return bytes;
}

std::uint64_t scene_view_inventory(const map_effective_view& view) noexcept {
    return 384U + surfaces_bytes(view.surfaces) + read_row * view.reads.size() + 96U * view.records.size() +
           64U * (view.known_empty.size() + view.unavailable.size());
}

std::uint64_t scene_product_inventory(const effective_product& product) noexcept {
    const auto source = product.context().source();
    auto bytes =
        scene_product_workspace(source) + 768U + transform_row * product.transforms().size() + product_rows(product);
    const auto& capture = product.context().enumeration();
    bytes += child_row * capture.children.size();
    const auto authored = capture.authored.geometry.patches.value_or(std::span<const effective_authored_patch>{});
    auto borrowed = authored.begin();
    for (const auto& row : source.patches) {
        const auto key = row.patch->data().key;
        while (borrowed != authored.end() && key_compare(borrowed->patch->data().key, key) < 0)
            ++borrowed;
        if (borrowed == authored.end() || borrowed->patch != row.patch)
            bytes += remapped_patch_bytes(row.patch->data());
    }
    for (const auto& row : product.paint_regions())
        bytes += row.retained_bytes;
    return bytes;
}

std::uint64_t scene_publication_index(const effective_source_input& source, const map_effective_view& view) noexcept {
    return 128U + 56U * (source.surfaces.size() + view.surfaces.size()) +
           88U * (source.patches.size() + view.reads.size());
}

std::uint64_t scene_publication_inventory(const scoped_scene& scene, const scene_witness& witness) noexcept {
    const auto& view = scene.acquisition().view();
    auto bytes = scene_product_inventory(scene.product()) + scene_view_inventory(view) + 128U +
                 8U * scene.surfaces().size() + 32U * scene.patches().size() +
                 witness_row * (witness.required.size() + witness.present.size() + witness.known_empty.size() +
                                witness.unavailable.size());
    if (const auto* foliage = scene.foliage())
        for (const auto& layer : foliage->layers)
            bytes += 64U + 8U * layer.advertised.size() + (64U + foliage::density_bytes) * layer.densities.size();
    return bytes;
}

} // namespace khaoz::worlddata::map
