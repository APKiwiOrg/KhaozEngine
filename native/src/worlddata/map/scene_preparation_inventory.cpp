#include "scene_preparation_inventory.hpp"

#include "effective_product.hpp"
#include "membership_byte_sizes.hpp"
#include "scene_foliage_acquire.hpp"
#include "scene_witness.hpp"
#include "scoped_scene.hpp"

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint64_t surface_row = 192;
constexpr std::uint64_t patch_row = 56;
constexpr std::uint64_t transform_row = 96;
constexpr std::uint64_t child_row = 304;
constexpr std::uint64_t payload_row = 448;
constexpr std::uint64_t native_surface_row = 288;
constexpr std::uint64_t witness_row = 64;

static_assert(!membership_byte_sizes::release_container_layout || sizeof(effective_child) <= child_row);
static_assert(!membership_byte_sizes::release_container_layout || sizeof(prefab_child) <= payload_row);
static_assert(sizeof(prefab_surface) <= native_surface_row);

std::uint64_t context_rows(const effective_enumeration& capture) noexcept {
    const auto native = capture.authored.geometry.selected_surfaces
                            ? capture.authored.geometry.selected_surfaces->size()
                            : capture.authored.geometry.surfaces.value_or(std::span<const root_surface>{}).size();
    auto bytes = native_surface_row * native + (child_row + payload_row) * capture.children.size() +
                 (payload_row + 256) * capture.standalone_ids.size() + 64U * capture.owners.size() +
                 64U * (capture.digest_parts.size() + capture.roofs.size()) + 32U * capture.storey_owners.size() +
                 96U * capture.light_frames.size() + 96U * capture.attachments.size();
    for (const auto& child : capture.children)
        bytes += 48U * child.dependencies.size();
    for (const auto& attachment : capture.attachments)
        bytes += 128U * attachment.children.size();
    return bytes;
}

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
        if (const auto* seam = std::get_if<surface_seam>(&record.value))
            bytes += 64U * seam->pairs.size();
        else if (const auto* chain = std::get_if<boundary_chain>(&record.value))
            bytes += 40U * chain->vertices.size();
        else if (const auto* portal = std::get_if<cave_portal>(&record.value))
            bytes += 32U * portal->interval.size();
        else if (const auto* footprint = std::get_if<space_footprint>(&record.value))
            bytes += 4U * footprint->slot_cells.size();
        else if (const auto* opening = std::get_if<horizontal_opening>(&record.value))
            bytes += 4U * opening->slot_cells.size();
        else if (const auto* link = std::get_if<vertical_link>(&record.value))
            bytes += 48U * (link->openings.size() + link->portals.size() + link->geometry_owners.size());
        else if (const auto* space = std::get_if<space_record>(&record.value))
            bytes += 16U * space->domain_tags.size() + 56U * (space->walls.size() + space->portals.size()) +
                     48U * space->links.size();
        else if (const auto* prism = std::get_if<prism_domain>(&record.value))
            bytes += domain_bytes(prism->footprint);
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
    return 2048U + context_rows(enumeration) + transform_row * enumeration.transforms.size();
}

std::uint64_t scene_product_workspace(const effective_source_input& source) noexcept {
    auto bytes = 512U + surfaces_bytes(source.surfaces) + patch_row * source.patches.size();
    for (const auto& row : source.patches)
        bytes += 128U * row.patch->data().records.size();
    return bytes;
}

std::uint64_t scene_product_inventory(const effective_product& product) noexcept {
    const auto source = product.context().source();
    const auto& capture = product.context().enumeration();
    auto bytes = scene_product_workspace(source) + context_rows(capture) +
                 transform_row * (capture.transforms.size() + product.seating().seated_transforms.size()) +
                 product_rows(product) + 192U * source.patches.size() + 64U * source.record_poses.size() +
                 48U * source.storeys.size();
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
    const auto source = scene.product().context().source();
    auto bytes = scene_product_inventory(scene.product()) + scene.acquisition().retained_bytes() +
                 8U * (source.surfaces.size() + view.surfaces.size()) + 32U * scene.patches().size() +
                 witness_row * (witness.required.size() + witness.present.size() + witness.known_empty.size() +
                                witness.unavailable.size());
    if (const auto* foliage = scene.foliage()) {
        bytes += 32U * (foliage->required.size() + foliage->present.size() + foliage->empty.size() +
                        foliage->unavailable.size());
        for (const auto& layer : foliage->layers)
            bytes += 64U + 8U * layer.advertised.size() + (64U + foliage::density_bytes) * layer.densities.size();
    }
    return bytes;
}

std::uint64_t scene_publication_excluded_bytes(const scoped_scene& scene) noexcept {
    constexpr std::uint64_t owners = 3456;
    static_assert(!membership_byte_sizes::release_container_layout ||
                  sizeof(effective_context) + sizeof(effective_enumeration) + sizeof(effective_product) +
                          sizeof(scoped_scene) <=
                      owners);
    const auto& product = scene.product();
    const auto& capture = product.context().enumeration();
    auto bytes = owners + scene.acquisition().excluded_bytes();
    if (scene.foliage())
        bytes += 288U;
    for (const auto& child : capture.children)
        bytes += 64U + child.key.key.size();
    for (const auto part : capture.digest_parts)
        bytes += 16U + part.size();
    // The authored patch handle and the effective patch index each own their digest text.
    constexpr std::size_t digest_pair_bytes = 160;
    bytes += digest_pair_bytes * product.context().source().patches.size();
    return bytes;
}

} // namespace khaoz::worlddata::map
