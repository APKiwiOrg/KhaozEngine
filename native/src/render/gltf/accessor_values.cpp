#include "accessor_values.hpp"

#include "accessor_layout.hpp"
#include "byte_view.hpp"
#include "refusal.hpp"
#include "tables.hpp"

#include <algorithm>
#include <cstdint>
#include <vector>

namespace khaoz::render::gltf {

// One component as the file holds it. A double holds every component of every type exactly.
double load_component(const byte_view& bytes, std::uint64_t offset, component_type type) {
    switch (type) {
    case component_type::i8:
        return static_cast<std::int8_t>(bytes.u8(offset));
    case component_type::u8:
        return bytes.u8(offset);
    case component_type::i16:
        return static_cast<std::int16_t>(bytes.u16(offset));
    case component_type::u16:
        return bytes.u16(offset);
    case component_type::u32:
        return bytes.u32(offset);
    case component_type::f32:
        break;
    }
    return bytes.f32(offset);
}

// The normalised forms of the format, as float divisions.
float decode(double raw, component_type type, bool normalized) noexcept {
    const float value = static_cast<float>(raw);
    if (!normalized)
        return value;
    switch (type) {
    case component_type::u8:
        return value / 255.0F;
    case component_type::u16:
        return value / 65535.0F;
    case component_type::i8:
        return std::max(value / 127.0F, -1.0F);
    case component_type::i16:
        return std::max(value / 32767.0F, -1.0F);
    case component_type::u32:
    case component_type::f32:
        break;
    }
    return value;
}

// For each element the last sparse entry that names it, as the loader of today applies them. Empty without any.
std::vector<std::uint32_t> replacements(const checked_accessor& accessor, subject at) {
    if (!accessor.sparse)
        return {};
    const checked_sparse& sparse = *accessor.sparse;
    const std::uint32_t width = component_bytes(sparse.key_type);
    std::vector<std::uint32_t> result(accessor.count, not_replaced);
    for (std::uint32_t entry = 0; entry < sparse.count; ++entry) {
        const auto key =
            static_cast<std::uint32_t>(load_component(sparse.keys, std::uint64_t{entry} * width, sparse.key_type));
        if (key >= accessor.count)
            refuse(refusal_reason::sparse_index_out_of_range, at, key, accessor.count);
        result[key] = entry;
    }
    return result;
}

} // namespace khaoz::render::gltf
