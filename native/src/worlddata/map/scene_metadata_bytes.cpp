#include "scene_metadata_bytes.hpp"

#include "root_surfaces.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"

#include <algorithm>

#include <bit>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

class scene_byte_count {
  public:
    void add(std::uint64_t count, std::uint64_t stride = 1) {
        constexpr auto max = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
        const auto remaining = max - static_cast<std::uint64_t>(bytes_);
        if (count > remaining / stride)
            throw not_exact(exact_status::overflow);
        bytes_ += static_cast<std::int64_t>(count * stride);
    }

    void text(std::string_view value) { add(value.size()); }
    [[nodiscard]] std::int64_t bytes() const noexcept { return bytes_; }

  private:
    std::int64_t bytes_ = 0;
};

template <typename Read> scene_bytes_result measured(Read read) noexcept {
    try {
        scene_byte_count count;
        read(count);
        return count.bytes();
    } catch (const not_exact& error) {
        return error.status;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::schema_malformed).operation("SceneResource.MetadataBytes");
    }
}

void body_bytes(scene_byte_count& count, const water_body& body) {
    count.add(256);
    count.add(body.domain.rects.size(), 32);
    count.add(body.domain.rings.size(), 64);
    count.add(body.covers.size(), 40);
    count.text(body.medium);
    count.text(body.render_material);
    count.text(body.display_name.value_or(""));
    for (const auto ring : body.domain.rings)
        count.add(ring.size(), 24);
    for (const auto& cover : body.covers) {
        count.text(cover.id);
        count.text(cover.anchor.surface_id);
    }
}

struct child_byte_fields {
    scene_byte_count& count;

    void operator()(const prefab_placement& row) const {
        count.text(row.asset_id.value_or(""));
        count.text(row.kind);
        count.add(48);
        for (const auto tag : row.tags)
            count.text(tag);
    }

    void operator()(const prefab_marker& row) const {
        count.text(row.name);
        count.text(row.role);
        for (const auto tag : row.tags)
            count.text(tag);
    }

    void operator()(const prefab_water_child& row) const {
        const auto* water = dynamic_cast<const water_block*>(row.water.get());
        if (!water || water->bodies().empty())
            reject(refusal(refusal_reason::schema_value_required).operation("SceneResource.MetadataBytes"));
        body_bytes(count, water->bodies().front());
    }

    template <typename T> void operator()(const T&) const {}
};

void child_bytes(scene_byte_count& count, const prefab_child& child) {
    count.text(child.key.key);
    for (const auto& reference : child.references) {
        count.text(reference.path);
        count.text(reference.target.id);
        count.add(32);
    }
    std::visit(child_byte_fields{count}, child.value);
}

struct record_byte_fields {
    scene_byte_count& count;

    void operator()(const surface_seam& row) const { count.add(row.pairs.size(), 64); }
    void operator()(const boundary_chain& row) const { count.add(row.vertices.size(), 8); }
    void operator()(const cave_portal& row) const { count.add(row.interval.size(), 32); }
    void operator()(const horizontal_opening& row) const { count.add(row.slot_cells.size(), 4); }
    void operator()(const space_footprint& row) const { count.add(row.slot_cells.size(), 4); }
    void operator()(const vertical_link& row) const {
        count.add(row.openings.size(), 8);
        count.add(row.portals.size(), 8);
        count.add(row.geometry_owners.size(), 8);
    }
    void operator()(const space_record& row) const {
        count.add(row.domain_tags.size(), 8);
        count.add(row.walls.size(), 8);
        count.add(row.portals.size(), 8);
        count.add(row.links.size(), 8);
    }
    void operator()(const prism_domain& row) const {
        count.add(row.footprint.rects.size(), 32);
        count.add(row.footprint.rings.size(), 8);
        for (const auto ring : row.footprint.rings)
            count.add(ring.size(), 24);
    }

    template <typename T> void operator()(const T&) const {}
};

std::size_t decoded_list_capacity(std::size_t count) noexcept {
    return count == 0 ? 0 : std::bit_ceil(std::max(std::size_t{4}, count));
}

std::size_t clone_list_capacity(std::size_t count) noexcept { return count == 0 ? 0 : std::max(std::size_t{4}, count); }

void patch_bytes(scene_byte_count& count, const surface_patch_view& patch, bool clone = false) {
    count.add(patch.heights.size(), 4);
    count.add(patch.cells.size(), 8);
    count.add(patch.presence.size(), 8);
    // The managed codec grows these three lists by adding items. Each list stores object references.
    const auto capacity = clone ? clone_list_capacity : decoded_list_capacity;
    count.add(capacity(patch.corner_dependencies.size()), 8);
    count.add(capacity(patch.edge_subdivisions.size()), 8);
    count.add(decoded_list_capacity(patch.records.size()), 8);
    for (const auto& record : patch.records)
        std::visit(record_byte_fields{count}, record.value);
}

const prefab_child* replacement(const prefab_override_value& value) noexcept {
    if (const auto* add = std::get_if<prefab_add_override>(&value))
        return add->value.get();
    if (const auto* replace = std::get_if<prefab_replace_override>(&value))
        return replace->value.get();
    return nullptr;
}

void override_bytes(scene_byte_count& count, const prefab_override& override_row) {
    for (auto* item = &override_row; item;) {
        count.add(64);
        count.text(item->child.key);
        if (const auto* child = replacement(item->value)) {
            child_bytes(count, *child);
            if (const auto* surface = std::get_if<prefab_surface_child>(&child->value))
                for (const auto& patch : surface->patches)
                    patch_bytes(count, patch.data());
        }
        if (const auto* placement = std::get_if<prefab_placement_override>(&item->value)) {
            count.text(placement->asset_id.value_or(""));
            if (placement->tags) {
                count.add(placement->tags->size(), 8);
                for (const auto tag : *placement->tags)
                    count.text(tag);
            }
        }
        const auto* removed = std::get_if<prefab_remove_override>(&item->value);
        item = removed ? removed->previous.get() : nullptr;
    }
}

} // namespace

scene_bytes_result scene_patch_bytes(const surface_patch_view& patch) noexcept {
    return measured([&](scene_byte_count& count) { patch_bytes(count, patch); });
}

scene_bytes_result scene_patch_clone_bytes(const surface_patch_view& patch) noexcept {
    return measured([&](scene_byte_count& count) { patch_bytes(count, patch, true); });
}

bool scene_patch_is_embedded(const map_root& root, const surface_patch& patch) noexcept {
    const auto embedded = root.patches();
    constexpr std::less<const surface_patch*> before;
    return !embedded.empty() && !before(&patch, embedded.data()) && before(&patch, embedded.data() + embedded.size());
}

scene_bytes_result scene_child_bytes(const prefab_child& child) noexcept {
    return measured([&](scene_byte_count& count) { child_bytes(count, child); });
}

scene_bytes_result scene_instance_bytes(const prefab_instance& instance) noexcept {
    return measured([&](scene_byte_count& count) {
        count.add(128);
        count.text(instance.id);
        count.text(instance.resource_id);
        count.text(instance.resource_sha256);
        count.add(instance.bindings.entries.size(), 32);
        count.add(instance.overrides.size(), 8);
        for (const auto& binding : instance.bindings.entries) {
            count.text(binding.child.key);
            count.text(binding.world_id);
        }
        for (const auto& row : instance.overrides)
            override_bytes(count, row);
    });
}

scene_bytes_result scene_foliage_bytes(const foliage::layer& layer) noexcept {
    return measured([&](scene_byte_count& count) {
        count.text(layer.id);
        count.add(layer.models.size(), 16);
        count.add(layer.materials.size(), 16);
        count.add(layer.allowed_materials.size(), 2);
        count.add(layer.chunks.size(), 80);
        count.add(layer.ordinals.size(), 24);
        count.add(layer.rules.size(), 64);
        count.add(layer.masks.size(), 96);
        count.add(layer.owners.size(), 64);
        for (const auto& model : layer.models)
            count.text(model.asset_id);
        for (const auto& material : layer.materials)
            count.text(material.resource_id);
    });
}

scene_bytes_result scene_water_bytes(const water_body& body) noexcept {
    return measured([&](scene_byte_count& count) { body_bytes(count, body); });
}

} // namespace khaoz::worlddata::map
