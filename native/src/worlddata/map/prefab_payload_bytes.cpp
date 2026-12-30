#include "membership_byte_sizes.hpp"
#include "patch_storage.hpp"
#include "prefab_reference_edit.hpp"
#include "water_block.hpp"

namespace khaoz::worlddata::map {
namespace {

std::uint64_t owned_value_bytes(const prefab_child_value& value) noexcept {
    if (const auto* surface = std::get_if<prefab_surface_child>(&value))
        return sizeof(surface_patch) * surface->patches.capacity();
    if (const auto* record = std::get_if<prefab_record_child>(&value))
        return patch_storage::retained_bytes(record->envelope);
    const bool water =
        std::holds_alternative<prefab_medium_child>(value) || std::holds_alternative<prefab_water_child>(value);
    return water ? sizeof(water_block) : 0;
}

} // namespace

std::uint64_t retained_children_bytes(const std::vector<prefab_child>& children) noexcept {
    std::uint64_t bytes = sizeof(prefab_child) * children.capacity();
    for (const auto& child : children)
        bytes += sizeof(prefab_reference_slot) * child.references.capacity() + owned_value_bytes(child.value);
    return bytes;
}

std::uint64_t prefab_remap_storage::retained_bytes() const noexcept {
    constexpr auto lookup_row = membership_byte_sizes::tree_links + membership_byte_sizes::id;
    return blocks.bytes() + lookup_row * (strings.size() + local_strings.size() + world_strings.size());
}

std::uint64_t prefab_child_product::retained_bytes() const noexcept {
    return sizeof(prefab_child_product) + sizeof(prefab_remap_storage) + storage_->retained_bytes() +
           retained_children_bytes(children_);
}

} // namespace khaoz::worlddata::map
