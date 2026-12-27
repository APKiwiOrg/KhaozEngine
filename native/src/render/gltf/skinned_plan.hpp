#pragma once

#include "document.hpp"
#include "skin_budget.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::render::gltf {

struct skinned_use {
    const primitive_row& primitive;
    skin_attributes attributes;
    std::uint32_t mesh;
    std::uint32_t primitive_in_mesh;
    std::uint32_t ordinal;
    std::uint32_t part;
    std::uint32_t base_vertex;
    std::uint32_t vertices;
};

struct skinned_part_plan {
    std::optional<material_index> material;
    std::uint32_t vertices = 0;
    std::uint32_t corners = 0;
    std::vector<std::uint32_t> uses{};
};

struct skinned_plan {
    skin_budget budget;
    std::vector<skinned_use> uses;
    std::vector<skinned_part_plan> parts;
};

[[nodiscard]] skinned_plan plan_skinned(const loaded_document& document, work_count& work, bool split_material,
                                        bool read_vertices);
void verify_coverage_skin(const document_tables& tables, const skinned_plan& plan);
[[nodiscard]] skin_index choose_skin(const document_tables& tables, std::uint32_t mesh);

} // namespace khaoz::render::gltf
