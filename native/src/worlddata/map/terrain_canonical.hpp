#pragma once

#include "posed_surface.hpp"
#include "scene_acquisition_admission.hpp"
#include "space_effective_view.hpp"

#include <compare>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <optional>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_face_key {
    std::string_view owner;
    std::optional<patch_key_view> patch;
    std::int32_t primitive;
    std::uint8_t parent;
    std::uint16_t child;
    boundary_side side;

    [[nodiscard]] std::strong_ordering operator<=>(const terrain_face_key& other) const noexcept;
    bool operator==(const terrain_face_key&) const noexcept = default;
};

enum class terrain_face_role : std::uint8_t { floor, ceiling, wall };

struct terrain_canonical_face {
    terrain_face_key key;
    terrain_face_role role;
    std::uint32_t a;
    std::uint32_t b;
    std::uint32_t c;
    float3 normal;
    surface_triangle triangle;
    paint_coverage paint;
    submission_anchor anchor;
};

struct terrain_canonical final {
    terrain_canonical() = default;
    terrain_canonical(std::shared_ptr<const scene_acquisition_admission::retention> held,
                      std::pmr::vector<std::pmr::vector<terrain_canonical_face>> storage,
                      std::pmr::vector<const terrain_canonical_face*> ordered) noexcept
        : ownership(std::move(held)), chunks(std::move(storage)), rows(std::move(ordered)) {}

    terrain_canonical(const terrain_canonical&) = delete;
    terrain_canonical& operator=(const terrain_canonical&) = delete;
    terrain_canonical(terrain_canonical&&) noexcept = default;
    terrain_canonical& operator=(terrain_canonical&& other) noexcept {
        if (this != &other) {
            // Steal the owning vectors together even when the destinations use a different resource.
            std::destroy_at(this);
            std::construct_at(this, std::move(other));
        }
        return *this;
    }

    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::pmr::vector<std::pmr::vector<terrain_canonical_face>> chunks;
    std::pmr::vector<const terrain_canonical_face*> rows;
    std::uint64_t retained_bytes = 0;
    std::uint64_t peak_bytes = 0;
    std::uint64_t prepared_faces = 0;
    std::size_t wall_source_walks = 0;
};

using terrain_canonical_result = std::variant<terrain_canonical, refusal>;

/// Prepares faces of a complete acquired terrain view, borrowing its owner IDs.
[[nodiscard]] terrain_canonical_result
capture_terrain(const map_effective_view& view, const scene_acquisition_admission& admission, bool terrain = true,
                std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

} // namespace khaoz::worlddata::map
