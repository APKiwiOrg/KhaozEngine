#pragma once

#include "gfx/device.hpp"
#include "khaoz/khaoz_assets.h"
#include "mesh_bounds.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

class asset_store;
class packed_rigid_instances;

struct recording_mesh {
    gfx::buffer_handle vertices;
    gfx::buffer_handle outline_normals;
    gfx::buffer_handle indices;
    uint32_t index_count{};
    gfx::index_format index_format{};
    mesh_shadow_bounds shadow_bounds{};
    float alpha_cutoff{};
    gfx::texture_handle albedo{};
    gfx::resource_binding water_domain;
    uint32_t ground_program{KHAOZ_ASSETS_PROGRAM_MODEL};
    uint64_t ground_material_key{};
    bool opaque_foliage{};

    [[nodiscard]] bool casts_shadows(bool terrain_casts) const noexcept {
        return terrain_casts || ground_program != KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT;
    }
    [[nodiscard]] bool cuts_out_shadow() const noexcept { return alpha_cutoff > 0.0F && albedo.id() != 0; }
};

class recording_meshes {
  public:
    recording_meshes() = default;
    explicit recording_meshes(std::span<const recording_mesh> meshes);
    void resolve(const packed_rigid_instances& rigid, const asset_store& assets);
    [[nodiscard]] const recording_mesh* operator[](std::size_t run) const noexcept {
        const auto& mesh = runs_[run].mesh;
        return mesh.vertices.id() != 0 ? &mesh : nullptr;
    }
    [[nodiscard]] std::span<const std::size_t> visible_models() const noexcept { return visible_models_; }

  private:
    friend class recording_mesh_bindings;
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;
    struct entry {
        recording_mesh mesh;
        const set_owner* draw_set{};
    };

    std::vector<entry> runs_;
    std::vector<std::size_t> visible_models_;
};

class recording_mesh_bindings {
  public:
    void resolve(const recording_meshes& meshes);
    [[nodiscard]] gfx::set_handle operator[](std::size_t run) const noexcept { return sets_[run]; }

  private:
    std::vector<gfx::set_handle> sets_;
};

} // namespace khaoz::render
