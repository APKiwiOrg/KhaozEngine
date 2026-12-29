#pragma once

#include "byte_view.hpp"
#include "tables.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <vector>

// Ranges, strides and alignment of every view and accessor, checked before any element is read.
namespace khaoz::render::gltf {

struct checked_view {
    byte_view bytes;
    std::uint64_t offset = 0; // in its buffer, for the alignment of its accessors
    std::uint32_t stride = 0;
    view_target target = view_target::none;
};

struct checked_sparse {
    std::uint32_t count = 0;
    component_type key_type = component_type::u16;
    byte_view keys;
    byte_view values;
};

struct checked_accessor {
    component_type component = component_type::f32;
    element_type element = element_type::scalar;
    bool normalized = false;
    std::uint32_t count = 0;
    std::uint32_t element_bytes = 0;
    std::uint32_t stride = 0; // between two elements, the element itself without a stride of its view
    std::optional<std::uint32_t> view;
    std::uint32_t offset = 0; // of the first element in its view
    byte_view base;           // from the first element to the end of the last, empty without a view
    std::optional<checked_sparse> sparse;
};

[[nodiscard]] std::vector<checked_view> check_views(std::span<const buffer_view_row> views,
                                                    std::span<const byte_view> buffers);

// Also refuses once the bytes that all accessors together decode pass their budget.
[[nodiscard]] std::vector<checked_accessor> check_accessors(std::span<const accessor_row> accessors,
                                                            std::span<const checked_view> views);

} // namespace khaoz::render::gltf
