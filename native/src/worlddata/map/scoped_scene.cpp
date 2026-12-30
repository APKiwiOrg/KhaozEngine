#include "scoped_scene.hpp"

#include "map_text.hpp"
#include "scene_foliage_acquire.hpp"
#include "scene_preparation_inventory.hpp"

#include <set>

namespace khaoz::worlddata::map {
namespace {

template <typename Include>
void merge_scene_patches(effective_source_input authored, const map_effective_view& acquired, Include include) {
    auto patch = authored.patches.begin();
    const auto end = authored.patches.end();
    for (const auto& read : acquired.reads) {
        while (patch != end && key_compare(patch->patch->data().key, read.key) < 0)
            include(*patch++);
        if (patch != end && key_compare(patch->patch->data().key, read.key) == 0)
            include(*patch++);
        else if (read.status == surface_patch_status::present)
            include(effective_patch_input{read.payload, read.digest});
    }
    while (patch != end)
        include(*patch++);
}

std::size_t patch_count(effective_source_input authored, const map_effective_view& acquired) noexcept {
    std::size_t count = 0;
    merge_scene_patches(authored, acquired, [&](const auto&) { ++count; });
    return count;
}

} // namespace

std::uint64_t scene_publication_index(const effective_source_input& source, const map_effective_view& view) noexcept {
    return 128U + 56U * (source.surfaces.size() + view.surfaces.size()) + 32U * patch_count(source, view);
}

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

    patches_.reserve(patch_count(authored, acquired));
    merge_scene_patches(authored, acquired, [&](const auto& row) { patches_.push_back(row); });
}

} // namespace khaoz::worlddata::map
