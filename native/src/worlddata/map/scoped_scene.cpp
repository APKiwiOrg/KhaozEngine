#include "scoped_scene.hpp"

#include "map_text.hpp"
#include "scene_foliage_acquire.hpp"

#include <map>
#include <set>

namespace khaoz::worlddata::map {

scoped_scene::scoped_scene(std::shared_ptr<const scene_generation> generation,
                           std::shared_ptr<const effective_product> product,
                           std::shared_ptr<const scoped_acquisition> view,
                           std::shared_ptr<const scene_foliage_result> foliage, const scene_acquisition_limits& limits)
    : generation_(std::move(generation)), product_(std::move(product)), acquisition_(std::move(view)),
      foliage_(std::move(foliage)), limits_(limits) {
    const auto authored = product_->context().source();
    const auto& acquired = acquisition_->view();
    std::set<std::string_view, ordinal_less> ids;
    surfaces_.reserve(authored.surfaces.size() + acquired.surfaces.size());
    const auto include_surfaces = [&](std::span<const effective_surface> rows) {
        for (const auto& row : rows)
            if (ids.insert(row.ground.id).second)
                surfaces_.push_back(&row);
    };
    include_surfaces(authored.surfaces);
    include_surfaces(acquired.surfaces);

    std::map<patch_key_view, effective_patch_input, surface_detail::key_less> patches;
    for (const auto& row : authored.patches)
        patches.emplace(row.patch->data().key, row);
    for (const auto& read : acquired.reads)
        if (read.status == surface_patch_status::present)
            patches.try_emplace(read.key, effective_patch_input{read.payload, read.digest});
    patches_.reserve(patches.size());
    for (const auto& row : patches)
        patches_.push_back(row.second);
}

std::uint64_t scoped_scene::retained_bytes() const noexcept {
    const auto& view = acquisition_->view();
    const auto context = product_->context().source();
    std::uint64_t bytes =
        sizeof(*this) + sizeof(effective_product) + sizeof(effective_context) + sizeof(scoped_acquisition) +
        surfaces_.capacity() * sizeof(const effective_surface*) + patches_.capacity() * sizeof(effective_patch_input) +
        context.surfaces.size_bytes() + context.patches.size_bytes() + view.surfaces.size_bytes() +
        view.reads.size_bytes() + view.records.size_bytes() + view.known_empty.size_bytes() +
        product_->transforms().size_bytes() + product_->building_intent().storeys.size() * sizeof(prefab_storey);
    for (const auto& row : patches_) {
        const auto& patch = row.patch->data();
        bytes += patch.heights.size_bytes() + patch.cells.size_bytes() + patch.presence.size_bytes() +
                 patch.corner_dependencies.size_bytes() + patch.edge_subdivisions.size_bytes() +
                 patch.records.size_bytes();
    }
    for (const auto& region : product_->paint_regions())
        bytes += region.retained_bytes;
    if (foliage_)
        for (const auto& layer : foliage_->layers)
            bytes += sizeof(layer) + layer.advertised.size() * sizeof(const foliage::chunk*) +
                     layer.densities.size() * (sizeof(foliage::density_read) + foliage::density_bytes);
    return bytes;
}

} // namespace khaoz::worlddata::map
