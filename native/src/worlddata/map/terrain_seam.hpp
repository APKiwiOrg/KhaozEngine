#pragma once

#include "terrain_boundary.hpp"

#include <map>
#include <memory_resource>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Keeps checked source metadata for one sheet or corner-owner operation.
class terrain_seam_sources {
  public:
    struct source {
        const effective_surface* surface;
        const surface_patch* patch;
        std::uint64_t boundary_bytes;
        std::pmr::vector<std::uint8_t> subdivisions;
        std::optional<validated_ground> ground;
        submission_anchor anchor{};
        std::optional<refusal> failure;
        exact_status precision = exact_status::ok;

        source(const effective_surface* surface_value, const surface_patch* payload, std::uint64_t bytes,
               std::pmr::memory_resource& memory)
            : surface(surface_value), patch(payload), boundary_bytes(bytes), subdivisions(&memory) {}

        [[nodiscard]] membership_patch_geometry geometry(const fp::FpScope& scope) const;
    };

    terrain_seam_sources(const map_effective_view& view, std::pmr::memory_resource& memory,
                         scene_acquisition_admission::workspace* admission = nullptr);

    [[nodiscard]] const source* read(const fp::FpScope& scope, patch_key_view key);
    [[nodiscard]] std::uint64_t boundary_bytes(patch_key_view key);

  private:
    struct patch_less {
        [[nodiscard]] bool operator()(patch_key_view first, patch_key_view second) const noexcept;
    };

    [[nodiscard]] source* find_or_add(patch_key_view key);
    void reserve(std::uint64_t bytes);

    const map_effective_view& view_;
    std::pmr::memory_resource& memory_;
    std::optional<scene_acquisition_admission::workspace> admission_;
    std::optional<std::pmr::map<patch_key_view, source, patch_less>> sources_;
};

/// Validates an acquired seam in finding order, with optional retention of typed findings.
[[nodiscard]] bool validate_terrain_seam(const fp::FpScope& scope, terrain_seam_sources& sources, std::string_view id,
                                         const surface_seam& seam, std::pmr::memory_resource& memory,
                                         std::pmr::vector<refusal>* findings = nullptr);

[[nodiscard]] bool validate_terrain_seam(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                                         const surface_seam& seam, std::pmr::memory_resource& memory,
                                         std::pmr::vector<refusal>* findings = nullptr);

/// Validates owner addresses and heights for the stored corners of one acquired patch.
void validate_terrain_corner_dependencies(const fp::FpScope& scope, const map_effective_view& view,
                                          const surface_patch& patch, std::pmr::vector<refusal>& findings,
                                          std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
