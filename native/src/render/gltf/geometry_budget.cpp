#include "geometry_budget.hpp"

#include "checked.hpp"
#include "content_checks.hpp"
#include "limits.hpp"
#include "refusal.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::gltf {

std::uint64_t primitive_corner_bound(const primitive_row& primitive,
                                     std::span<const checked_accessor> accessors) noexcept {
    if (primitive.mode < 4)
        return 0;
    const auto position =
        std::ranges::find(primitive.attributes, attribute_semantic::position, &attribute_row::semantic);
    if (position == primitive.attributes.end())
        return 0;
    const auto source = primitive.indices.value_or(position->accessor);
    const std::uint64_t count = accessors[source.get()].count;
    if (primitive.mode == 4)
        return count - count % 3;
    return count < 3 ? 0 : (count - 2) * 3;
}

std::uint32_t budget_geometry(const document_tables& tables, const checked_content& content, work_count& work,
                              std::uint32_t copies) {
    work.start_output();
    checked corners{0};
    std::uint32_t ordinal = 0;
    for (std::size_t mesh = 0; mesh < tables.meshes.size(); ++mesh) {
        const std::uint32_t uses = std::max(content.mesh_uses[mesh], std::uint32_t{1});
        for (const primitive_row& primitive : tables.meshes[mesh].primitives) {
            const subject at{gltf_table::primitives, ordinal++};
            const auto count = checked{primitive_corner_bound(primitive, content.accessors)} * uses;
            corners = corners + count;
            work.keep_corners((count * copies).value(at), at);
        }
    }
    const std::uint64_t count = corners.value({});
    work.visit((corners * copies).value({}), {});
    return static_cast<std::uint32_t>(count);
}

} // namespace khaoz::render::gltf
