#include "primitive_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::render::gltf {
namespace {

bool vertex_format(const checked_accessor& accessor, element_type element, bool quantized) noexcept {
    return accessor.element == element &&
           (quantized || (accessor.component == component_type::f32 && !accessor.normalized));
}

bool joint_format(const checked_accessor& accessor) noexcept {
    return accessor.element == element_type::vec4 && !accessor.normalized &&
           (accessor.component == component_type::u8 || accessor.component == component_type::u16 ||
            accessor.component == component_type::f32);
}

bool weight_format(const checked_accessor& accessor) noexcept {
    if (accessor.element != element_type::vec4)
        return false;
    if (accessor.component == component_type::f32)
        return true;
    return accessor.normalized &&
           (accessor.component == component_type::u8 || accessor.component == component_type::u16);
}

std::uint32_t fewest_indices(std::uint32_t mode) noexcept { return mode >= 5 ? 3 : (mode == 2 || mode == 3) ? 2 : 1; }

std::uint32_t index_group(std::uint32_t mode) noexcept { return mode == 4 ? 3 : mode == 1 ? 2 : 1; }

struct index_use {
    accessor_index accessor;
    std::uint32_t mode;
    std::uint32_t vertices;
    bool positioned;
};

void check_indices(const index_use& use, const primitive_context& context, accessor_scans& scans, subject at,
                   std::optional<refusal>& undrawn) {
    const accessor_index index = use.accessor;
    const checked_accessor& accessor = context.accessors[index.get()];
    const bool format = accessor.element == element_type::scalar && !accessor.normalized &&
                        (accessor.component == component_type::u8 || accessor.component == component_type::u16 ||
                         accessor.component == component_type::u32);
    if (!format)
        refuse(refusal_reason::index_format, at, static_cast<std::uint64_t>(accessor.component));
    if (accessor.sparse)
        refuse(refusal_reason::index_sparse, at, index.get());
    if (accessor.view) {
        const checked_view& view = context.views[*accessor.view];
        if (view.target == view_target::vertices)
            refuse(refusal_reason::index_view_target, at, *accessor.view);
        if (view.stride != 0)
            refuse(refusal_reason::index_view_strided, at, view.stride);
    }
    if (accessor.count < fewest_indices(use.mode) || accessor.count % index_group(use.mode) != 0)
        refuse(refusal_reason::index_count_for_mode, at, accessor.count, use.mode);
    const accessor_facts& facts = scans.facts(index);
    if (facts.largest_integer >= use.vertices) {
        // The loader of today names an index only out of a drawn triangle, and looks through every mesh for one.
        if (use.positioned && use.mode >= 4) {
            if (const auto drawn = scans.drawn_index_past(use.mode, index, use.vertices))
                refuse(refusal_reason::index_past_vertices, at, *drawn, use.vertices);
        }
        if (!undrawn)
            undrawn = refusal{refusal_reason::index_past_vertices_undrawn, at.table, at.index, facts.largest_integer,
                              use.vertices};
    }
    if (facts.restart)
        refuse(refusal_reason::index_restart_value, at, *facts.restart);
}

struct placed {
    std::uint32_t view;
    std::uint64_t begin;
    std::uint64_t end;
    std::uint32_t accessor;
};

// Accessors that share a view without a stride must not overlap. With a stride the view checks have already shown
// that every element fits it. Sorted, so that the work stays n log n in the number of attributes.
void check_shared_views(const primitive_row& primitive, const primitive_context& context, subject at) {
    std::vector<placed> used;
    used.reserve(primitive.attributes.size());
    for (const attribute_row& attribute : primitive.attributes) {
        const checked_accessor& accessor = context.accessors[attribute.accessor.get()];
        if (accessor.view)
            used.push_back({*accessor.view, accessor.offset,
                            accessor.offset + std::uint64_t{accessor.stride} * accessor.count,
                            attribute.accessor.get()});
    }
    std::sort(used.begin(), used.end(), [](const placed& a, const placed& b) {
        return a.view != b.view ? a.view < b.view : a.begin != b.begin ? a.begin < b.begin : a.accessor < b.accessor;
    });
    used.erase(std::unique(used.begin(), used.end(),
                           [](const placed& a, const placed& b) { return a.accessor == b.accessor; }),
               used.end());
    for (std::size_t item = 1; item < used.size(); ++item) {
        const placed& before = used[item - 1];
        const placed& here = used[item];
        // The ends rise with the begins in a view without overlap, so the neighbour is enough.
        if (here.view == before.view && context.views[here.view].stride == 0 && here.begin < before.end)
            refuse(refusal_reason::attribute_overlap, at, here.accessor);
    }
}

struct weight_sets {
    std::optional<accessor_index> first;
    std::optional<accessor_index> second;
};

void check_weights(const weight_sets& sets, const primitive_context& context, accessor_scans& scans, subject at) {
    const auto has_bytes = [&](const std::optional<accessor_index>& set) {
        return set && context.accessors[set->get()].view.has_value();
    };
    if (sets.second && has_bytes(sets.second)) {
        if (!sets.first || !has_bytes(sets.first))
            refuse(refusal_reason::weight_set_missing, at, sets.second->get());
        const component_type first = context.accessors[sets.first->get()].component;
        const component_type second = context.accessors[sets.second->get()].component;
        if (first != second)
            refuse(refusal_reason::weight_sets_differ, at, static_cast<std::uint64_t>(second),
                   static_cast<std::uint64_t>(first));
        if (const auto bad = scans.bad_weight_pair(*sets.first, *sets.second))
            refuse(refusal_reason::weight_sum, at, *bad);
    } else if (sets.first && has_bytes(sets.first)) {
        if (const auto bad = scans.facts(*sets.first).bad_weights)
            refuse(refusal_reason::weight_sum, at, *bad);
    }
    // The sum judges the base data alone, and a build hands out what a sparse part lays over it.
    if (sets.first && context.accessors[sets.first->get()].sparse)
        scans.require_finite(*sets.first);
}

void check_attribute(const attribute_row& attribute, const primitive_context& context,
                     std::optional<std::uint64_t> max_joints, accessor_scans& scans, subject at) {
    const checked_accessor& accessor = context.accessors[attribute.accessor.get()];
    const auto require_format = [&](bool allowed) {
        if (!allowed)
            refuse(refusal_reason::attribute_format, at, static_cast<std::uint64_t>(attribute.semantic));
    };
    switch (attribute.semantic) {
    case attribute_semantic::position:
        require_format(vertex_format(accessor, element_type::vec3, context.quantized));
        if (const auto bad = scans.facts(attribute.accessor).not_finite)
            refuse(refusal_reason::position_not_finite, at, *bad);
        break;
    case attribute_semantic::normal:
        require_format(vertex_format(accessor, element_type::vec3, context.quantized));
        if (const auto bad = scans.facts(attribute.accessor).not_unit)
            refuse(refusal_reason::normal_not_unit, at, *bad);
        break;
    case attribute_semantic::tangent: {
        require_format(vertex_format(accessor, element_type::vec3, context.quantized) ||
                       vertex_format(accessor, element_type::vec4, context.quantized));
        const accessor_facts& facts = scans.facts(attribute.accessor);
        if (accessor.element == element_type::vec4 && facts.bad_sign)
            refuse(refusal_reason::tangent_sign, at, *facts.bad_sign);
        if (facts.not_unit)
            refuse(refusal_reason::tangent_not_unit, at, *facts.not_unit);
        break;
    }
    case attribute_semantic::joints_0:
    case attribute_semantic::joints_1: {
        require_format(joint_format(accessor));
        const accessor_facts& facts = scans.facts(attribute.accessor);
        if (facts.not_finite)
            refuse(refusal_reason::joint_invalid, at, *facts.not_finite);
        if (facts.negative)
            refuse(refusal_reason::joint_invalid, at, *facts.negative);
        // Without a skin the loader of today holds a joint below the largest int.
        const std::uint64_t joints = max_joints.value_or(2147483647);
        if (facts.largest >= static_cast<float>(joints)) {
            // A float joint can be far past every integer type, where a conversion is undefined.
            const auto found = static_cast<std::uint64_t>(std::min(facts.largest, 4294967296.0F));
            refuse(refusal_reason::joint_out_of_range, at, found, joints);
        }
        break;
    }
    case attribute_semantic::weights_0:
    case attribute_semantic::weights_1:
        require_format(weight_format(accessor));
        break;
    case attribute_semantic::texcoord_0:
    case attribute_semantic::color_0:
        scans.require_finite(attribute.accessor);
        break;
    case attribute_semantic::other:
        break;
    }
}

} // namespace

void check_primitive(const primitive_row& primitive, const primitive_context& context,
                     std::optional<std::uint64_t> max_joints, accessor_scans& scans, subject at,
                     std::optional<refusal>& undrawn) {
    if (primitive.mode > 6)
        refuse(refusal_reason::primitive_mode_unknown, at, primitive.mode, 6);
    std::uint32_t vertices = 0;
    weight_sets weights;
    bool positioned = false;
    for (std::size_t item = 0; item < primitive.attributes.size(); ++item) {
        const attribute_row& attribute = primitive.attributes[item];
        const std::uint32_t count = context.accessors[attribute.accessor.get()].count;
        if (item != 0 && count != vertices)
            refuse(refusal_reason::attribute_count_mismatch, at, count, vertices);
        vertices = count;
        positioned = positioned || attribute.semantic == attribute_semantic::position;
        if (attribute.semantic == attribute_semantic::weights_0)
            weights.first = attribute.accessor;
        if (attribute.semantic == attribute_semantic::weights_1)
            weights.second = attribute.accessor;
    }
    if (primitive.indices)
        check_indices({*primitive.indices, primitive.mode, vertices, positioned}, context, scans, at, undrawn);
    check_shared_views(primitive, context, at);
    for (const attribute_row& attribute : primitive.attributes)
        check_attribute(attribute, context, max_joints, scans, at);
    check_weights(weights, context, scans, at);
}

} // namespace khaoz::render::gltf
