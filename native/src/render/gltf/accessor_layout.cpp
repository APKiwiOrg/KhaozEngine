#include "accessor_layout.hpp"

#include "checked.hpp"
#include "limits.hpp"

#include <cstddef>

namespace khaoz::render::gltf {
namespace {

constexpr std::uint64_t smallest_stride = 4;
constexpr std::uint64_t largest_stride = 252;

bool integer_key(component_type type) noexcept {
    return type == component_type::u8 || type == component_type::u16 || type == component_type::u32;
}

checked_view check_view(const buffer_view_row& row, std::span<const byte_view> buffers, subject at) {
    if (row.length == 0)
        refuse(refusal_reason::view_empty, at);
    const byte_view& buffer = buffers[row.buffer.get()];
    const std::uint64_t end = (checked{row.offset} + row.length).value(at);
    if (end > buffer.size())
        refuse(refusal_reason::view_past_buffer, at, end, buffer.size());
    if (row.stride != 0) {
        const bool inside = row.stride >= smallest_stride && row.stride <= largest_stride && row.stride % 4 == 0;
        if (!inside || row.target == view_target::indices)
            refuse(refusal_reason::view_stride_invalid, at, row.stride, largest_stride);
        if (row.stride > row.length)
            refuse(refusal_reason::view_stride_over_length, at, row.stride, row.length);
    }
    return {buffer.slice(row.offset, row.length).about(at), row.offset, narrow_u32(row.stride, at), row.target};
}

// What an accessor or a sparse part reads from its view: count elements from offset, stride bytes apart.
struct element_run {
    std::uint64_t offset;
    std::uint64_t count;
    std::uint64_t stride;
    std::uint64_t element_bytes;
    component_type component;
};

// The bytes of the run, which lie inside the view and are aligned for their components.
byte_view elements_in(const checked_view& view, const element_run& run, subject at) {
    const std::uint64_t width = component_bytes(run.component);
    const std::uint64_t from_buffer = (checked{view.offset} + run.offset).value(at);
    if (run.offset % width != 0 || from_buffer % width != 0)
        refuse(refusal_reason::accessor_unaligned, at, from_buffer, width);
    const std::uint64_t length = (checked{run.stride} * (run.count - 1) + run.element_bytes).value(at);
    const std::uint64_t end = (checked{run.offset} + length).value(at);
    if (end > view.bytes.size())
        refuse(refusal_reason::accessor_past_view, at, end, view.bytes.size());
    return view.bytes.slice(run.offset, length).about(at);
}

checked_sparse check_sparse(const sparse_row& row, const checked_accessor& accessor,
                            std::span<const checked_view> views, subject at) {
    if (row.count == 0)
        refuse(refusal_reason::sparse_empty, at);
    require_within(limits::sparse_entries(accessor.count), row.count, at);
    if (!integer_key(row.key_type))
        refuse(refusal_reason::sparse_index_type, at, static_cast<std::uint64_t>(row.key_type));
    const checked_view& keys = views[row.key_view.get()];
    const checked_view& values = views[row.value_view.get()];
    // The format forbids a stride and a target here, and reading keys and values through one would be ambiguous.
    for (const checked_view* view : {&keys, &values}) {
        if (view->stride != 0 || view->target != view_target::none)
            refuse(refusal_reason::sparse_view_strided, at, view->stride);
    }
    const std::uint64_t key_bytes = component_bytes(row.key_type);
    checked_sparse result;
    result.count = narrow_u32(row.count, at);
    result.key_type = row.key_type;
    result.keys = elements_in(keys, {row.key_offset, row.count, key_bytes, key_bytes, row.key_type}, at);
    result.values = elements_in(
        values, {row.value_offset, row.count, accessor.element_bytes, accessor.element_bytes, accessor.component}, at);
    return result;
}

checked_accessor check_accessor(const accessor_row& row, std::span<const checked_view> views, subject at) {
    if (row.count == 0)
        refuse(refusal_reason::accessor_empty, at);
    require_within(limits::accessor_elements, row.count, at);
    const bool wide = row.component == component_type::u32 || row.component == component_type::f32;
    if (row.normalized && wide)
        refuse(refusal_reason::accessor_normalized_type, at, static_cast<std::uint64_t>(row.component));
    if (row.offset && !row.view)
        refuse(refusal_reason::accessor_offset_without_view, at, *row.offset);
    const std::size_t components = component_count(row.element);
    if (!row.min.empty() || !row.max.empty()) {
        const std::size_t wrong = row.min.size() != components ? row.min.size() : row.max.size();
        if (wrong != components)
            refuse(refusal_reason::accessor_bounds_size, at, wrong, components);
    }

    checked_accessor result;
    result.component = row.component;
    result.element = row.element;
    result.normalized = row.normalized;
    result.count = narrow_u32(row.count, at);
    result.element_bytes = component_count(row.element) * component_bytes(row.component);
    result.stride = result.element_bytes;
    if (row.view) {
        const checked_view& view = views[row.view->get()];
        if (view.stride != 0 && view.stride < result.element_bytes)
            refuse(refusal_reason::accessor_stride_below_element, at, view.stride, result.element_bytes);
        const bool index_format = row.element == element_type::scalar && !row.normalized && integer_key(row.component);
        if (view.target == view_target::indices && !index_format)
            refuse(refusal_reason::index_view_format, at, static_cast<std::uint64_t>(row.component));
        if (view.target == view_target::vertices && view.stride == 0 && result.element_bytes % 4 != 0)
            refuse(refusal_reason::vertex_element_unaligned, at, result.element_bytes, 4);
        result.stride = view.stride != 0 ? view.stride : result.element_bytes;
        result.view = row.view->get();
        const std::uint64_t offset = row.offset.value_or(0);
        result.base = elements_in(view, {offset, row.count, result.stride, result.element_bytes, row.component}, at);
        result.offset = narrow_u32(offset, at);
    }
    if (row.sparse)
        result.sparse = check_sparse(*row.sparse, result, views, at);
    return result;
}

} // namespace

std::vector<checked_view> check_views(std::span<const buffer_view_row> views, std::span<const byte_view> buffers) {
    std::vector<checked_view> result;
    result.reserve(views.size());
    for (std::uint32_t index = 0; index < views.size(); ++index)
        result.push_back(check_view(views[index], buffers, {gltf_table::buffer_views, index}));
    return result;
}

std::vector<checked_accessor> check_accessors(std::span<const accessor_row> accessors,
                                              std::span<const checked_view> views) {
    std::vector<checked_accessor> result;
    result.reserve(accessors.size());
    checked decoded{0};
    for (std::uint32_t index = 0; index < accessors.size(); ++index) {
        const subject at{gltf_table::accessors, index};
        result.push_back(check_accessor(accessors[index], views, at));
        const checked_accessor& last = result.back();
        decoded = decoded + checked{last.count} * component_count(last.element) * 4;
        // The table of the last sparse entry for each element.
        if (last.sparse)
            decoded = decoded + checked{last.count} * 4;
        require_within(limits::decoded_bytes, decoded.value(at), at);
    }
    return result;
}

} // namespace khaoz::render::gltf
