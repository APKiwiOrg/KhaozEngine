#include "scene_dependencies.hpp"

#include "water_block.hpp"

namespace khaoz::worlddata::map {
namespace {

struct dependencies {
    scene_dependency_visitor visitor;

    void key(std::string_view kind, std::string_view id) const noexcept { visitor.visit(visitor.context, {kind, id}); }

    void record(record_ref ref) const noexcept { key("Record", ref.id); }
    void record(const std::optional<record_ref>& ref) const noexcept {
        if (ref)
            record(*ref);
    }

    void records(std::span<const record_ref> refs) const noexcept {
        for (const auto& ref : refs)
            record(ref);
    }

    void reference(const prefab_reference& ref) const noexcept { key(ref.kind, ref.id); }

    void references(std::span<const prefab_reference> refs) const noexcept {
        for (const auto& ref : refs)
            reference(ref);
    }
};

struct record_dependencies {
    dependencies send;

    void operator()(const wall_strip& row) const noexcept {
        send.record(row.lower_chain);
        send.record(row.upper_chain);
    }

    void operator()(const cave_portal& row) const noexcept {
        send.record(row.from_space);
        send.record(row.to_space);
        send.record(row.band_bottom);
        send.record(row.band_top);
    }

    void operator()(const vertical_link& row) const noexcept {
        send.record(row.upper_space);
        send.record(row.lower_space);
        send.records(row.openings);
        send.records(row.portals);
        send.records(row.geometry_owners);
    }

    void operator()(const space_record& row) const noexcept {
        send.record(row.parent);
        send.record(row.alias_of);
        for (const auto& wall : row.walls)
            send.record(wall.record);
        for (const auto& portal : row.portals)
            send.record(portal.record);
        send.records(row.links);
    }

    void operator()(const prism_domain& row) const noexcept {
        send.record(row.space);
        send.record(row.parent);
    }

    void operator()(const space_footprint& row) const noexcept {
        send.record(row.space);
        send.record(row.lower.opening);
        send.record(row.upper.opening);
    }

    template <typename T> void operator()(const T&) const noexcept {}
};

struct child_dependencies {
    dependencies send;

    void operator()(const prefab_placement& row) const noexcept {
        if (row.support_binding)
            scene_binding_dependencies(*row.support_binding, send.visitor);
    }

    void operator()(const prefab_surface_child& row) const noexcept {
        if (row.surface.paint_target_surface_id)
            send.key("Surface", *row.surface.paint_target_surface_id);
        if (row.surface.indoor_span)
            send.record(row.surface.indoor_span->parent_space);
    }

    void operator()(const prefab_record_child& row) const {
        send.key("Surface", row.anchor.surface_id);
        const auto rows = row.envelope.data().records;
        if (!rows.empty())
            std::visit(record_dependencies{send}, rows.front().value);
    }

    void operator()(const prefab_water_child& row) const noexcept {
        const auto* block = dynamic_cast<const water_block*>(row.water.get());
        if (block && !block->bodies().empty()) {
            const auto& body = block->bodies().front();
            send.records(body.covers);
            send.key("WaterMedium", body.medium);
        }
    }

    void operator()(const prefab_light& row) const noexcept {
        if (row.owner)
            send.reference(*row.owner);
    }

    void operator()(const prefab_marker& row) const noexcept {
        if (row.support_binding) {
            const auto& binding = *row.support_binding;
            send.key(binding.kind == "Space" ? "Record" : "Surface", binding.id);
        }
    }

    void operator()(const prefab_roof_link& row) const noexcept {
        send.reference(row.roof);
        send.references(row.rooms);
        send.references(row.groups);
    }

    void operator()(const prefab_roof_group& row) const noexcept { send.references(row.rooms); }

    template <typename T> void operator()(const T&) const noexcept {}
};

} // namespace

std::optional<refusal> scene_dependencies(const prefab_child& child, scene_dependency_visitor visitor) noexcept {
    const dependencies send{visitor};
    for (const auto& slot : child.references)
        send.reference(slot.target);
    try {
        std::visit(child_dependencies{send}, child.value);
    } catch (const std::bad_variant_access&) {
        return refusal(refusal_reason::schema_malformed).operation("SceneResource.Dependencies");
    }
    return {};
}

void scene_record_dependencies(const topology_record& record, scene_dependency_visitor visitor) {
    std::visit(record_dependencies{{visitor}}, record.value);
}

void scene_binding_dependencies(const prefab_placement_binding& binding, scene_dependency_visitor visitor) noexcept {
    const dependencies send{visitor};
    if (binding.surface_id)
        send.key("Surface", *binding.surface_id);
    if (binding.space_id)
        send.key("Record", *binding.space_id);
}

} // namespace khaoz::worlddata::map
