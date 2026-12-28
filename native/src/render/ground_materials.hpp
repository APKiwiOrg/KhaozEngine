#pragma once

#include "asset_checks.hpp"
#include "program_table.hpp"
#include "rigid_binding_table.hpp"
#include "texture_arrays.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <map>
#include <tuple>
#include <utility>
#include <vector>

namespace khaoz::render {

// What the opaque pass draws a mesh with. Ground without a set draws nothing, because its material is gone.
struct ground_surface {
    uint32_t program{KHAOZ_ASSETS_PROGRAM_MODEL};
    uint64_t material_key{};
    gfx::set_handle set;

    [[nodiscard]] bool is_ground() const noexcept { return program != KHAOZ_ASSETS_PROGRAM_MODEL; }
};

// The ground that a mesh names. Without a material it only casts.
struct ground_use {
    resource_token material;
    uint32_t program;
};

// The shapes of set 1 among the ground programs.
enum class ground_set : uint8_t { tile, relief, splat };
inline constexpr std::size_t ground_set_count = 3;

// The texture arrays and materials of ground meshes. A material owns its sets, which end with the shared shadow rows.
class ground_material_store {
  public:
    using set_owner = gfx::owned_handle<gfx::object_kind::resource_set>;
    using buffer_owner = gfx::owned_handle<gfx::object_kind::buffer>;

    // One for each shape of set 1. A shape that the family of the material does not draw with stays empty.
    using material_sets = std::array<set_owner, ground_set_count>;

    static constexpr std::array<uint32_t, 4> shadow_slots{7, 8, 9, 10};
    using shadow_rows = std::array<gfx::resource_binding, shadow_slots.size()>;

    // Sets for every material whose shadow rows moved, made before any of them is swapped in.
    struct rebinding {
        shadow_rows rows{};
        std::vector<std::pair<resource_token, material_sets>> sets;
    };

    ground_material_store(gfx::device gpu, const program_table& programs)
        : gpu_(gpu), programs_(programs), arrays_(gpu) {}

    [[nodiscard]] texture_array_store& arrays() noexcept { return arrays_; }
    [[nodiscard]] const texture_array_store& arrays() const noexcept { return arrays_; }
    static void require_params(const khaoz_assets_ground_material_desc& desc, stream_source source);
    void require_arrays(const khaoz_assets_ground_material_desc& desc) const;
    resource_token create(const khaoz_assets_ground_material_desc& desc, const rigid_binding_table& bindings);
    // Makes the material of a token from its written params, which stay with the caller when it is refused.
    void publish(resource_token token, const khaoz_assets_ground_material_desc& desc, buffer_owner& params,
                 const rigid_binding_table& bindings);
    void unpublish(resource_token token);
    void read(resource_token token, void* bytes, uint32_t byte_count) const;
    void release(resource_token token);
    void abandon() noexcept;
    void clear() noexcept;

    [[nodiscard]] rebinding rebind(const rigid_binding_table& bindings);
    void replace(rebinding& next);

    void require_program(const ground_use& use) const;
    [[nodiscard]] ground_surface surface(const ground_use& use) const noexcept;
    [[nodiscard]] const set_owner* surface_binding(const ground_use& use, uint64_t& material_key) const noexcept;

  private:
    struct entry {
        uint64_t caller_key{};
        uint32_t family{};
        bool published{true};
        std::array<resource_token, 2> arrays{}; // Albedo, then the surface or the normals of a family that has them.
        buffer_owner params;
        uint32_t params_bytes{};
        gfx::sampler_handle sampler;
        shadow_rows rows{};
        material_sets sets;
    };

    using layout_owner = gfx::owned_handle<gfx::object_kind::resource_layout>;
    using sampler_owner = gfx::owned_handle<gfx::object_kind::sampler>;
    // Filter, greatest anisotropy and level bias.
    using sampling = std::tuple<uint32_t, uint32_t, int32_t>;

    [[nodiscard]] gfx::layout_handle layout(ground_set shape);
    [[nodiscard]] gfx::sampler_handle sampler(const khaoz_assets_ground_material_desc& desc);
    [[nodiscard]] material_sets create_sets(const entry& material, gfx::buffer_handle params, const shadow_rows& rows);
    [[nodiscard]] set_owner create_set(const entry& material, gfx::buffer_handle params, const shadow_rows& rows,
                                       ground_set shape);
    void forget_name(const entry& material, resource_token token);

    gfx::device gpu_;
    const program_table& programs_;
    texture_array_store arrays_;
    std::array<layout_owner, ground_set_count> layouts_;
    // One for every sampling a material asked for. Nearly all of them share the default.
    std::map<sampling, sampler_owner> samplers_;
    std::map<resource_token, entry> materials_;
    std::map<uint64_t, resource_token> names_;
};

} // namespace khaoz::render
