#pragma once

#include "gfx/types.hpp"

#include <vector>

namespace khaoz::render {

enum class rigid_binding_owner : uint8_t {
    frame,
    point_lights,
    material,
    cascade,
    point_shadows,
    atmosphere,
    interior_cut,
    water
};

struct rigid_binding_definition {
    uint32_t slot;
    rigid_binding_owner owner;
    gfx::resource_kind kind;
};

inline constexpr auto rigid_binding_owners = [] {
    using enum rigid_binding_owner;
    using enum gfx::resource_kind;
    return std::array{
        rigid_binding_definition{0, frame, uniform_buffer},
        rigid_binding_definition{1, point_lights, structured_read},
        rigid_binding_definition{2, point_lights, structured_read},
        rigid_binding_definition{3, material, sampled_texture},
        rigid_binding_definition{4, material, sampled_texture},
        rigid_binding_definition{5, material, sampled_texture},
        rigid_binding_definition{6, material, sampler},
        rigid_binding_definition{7, cascade, sampled_texture},
        rigid_binding_definition{8, cascade, sampler},
        rigid_binding_definition{9, point_shadows, sampled_texture},
        rigid_binding_definition{10, point_shadows, sampled_texture},
        rigid_binding_definition{11, atmosphere, uniform_buffer},
        rigid_binding_definition{12, atmosphere, sampled_texture},
        rigid_binding_definition{13, atmosphere, sampler},
        rigid_binding_definition{14, interior_cut, sampled_texture},
        rigid_binding_definition{15, water, structured_read},
        rigid_binding_definition{16, water, sampled_texture},
        rigid_binding_definition{17, water, sampler},
        rigid_binding_definition{18, material, sampler},
        rigid_binding_definition{19, material, sampler},
        rigid_binding_definition{20, material, sampled_texture},
        rigid_binding_definition{21, material, sampler},
        rigid_binding_definition{22, material, uniform_buffer},
    };
}();

struct rigid_material_bindings {
    std::array<gfx::texture_handle, 4> maps{};
    gfx::buffer_handle params{};
};

class rigid_binding_table {
  public:
    void publish(rigid_binding_owner owner, uint32_t slot, gfx::resource_binding resource);
    // The rows so far stay alive with the renderer, so a set may name them after a later row took their slot.
    void keep_rows() noexcept { kept_ = shared_; }
    // The resources of the recorded rows that no row names any more and nobody keeps.
    [[nodiscard]] std::vector<uint64_t> retired_since(const rigid_binding_table& recorded) const;
    [[nodiscard]] uint64_t generation() const noexcept { return generation_; }
    // The row every rigid set binds at the slot unless its material brings its own.
    [[nodiscard]] const gfx::resource_binding& shared(uint32_t slot) const { return shared_.at(slot); }
    [[nodiscard]] auto for_material(const rigid_material_bindings& material, gfx::sampler_handle sampler) const
        -> std::array<gfx::resource_binding, rigid_binding_owners.size()>;

  private:
    using row_set = std::array<gfx::resource_binding, rigid_binding_owners.size()>;

    row_set shared_{};
    row_set kept_{};
    uint64_t generation_{};
};

} // namespace khaoz::render
