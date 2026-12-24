#pragma once

#include "program_table.hpp"
#include "rigid_binding_table.hpp"

namespace khaoz::render {

// Set 1 of model.skinned in binding order. Each entry is the slot of the rigid set that holds the same row.
inline constexpr std::array<uint32_t, 13> skinned_material_slots{3, 4, 5, 6, 7, 8, 9, 10, 18, 19, 20, 21, 22};

class skinned_material_sets {
  public:
    using rigid_rows = std::array<gfx::resource_binding, rigid_binding_owners.size()>;

    explicit skinned_material_sets(gfx::device gpu) : gpu_(gpu) {}
    [[nodiscard]] gfx::owned_handle<gfx::object_kind::resource_set> create(const program_table& programs,
                                                                           const rigid_rows& rows);
    void clear() noexcept;
    void abandon() noexcept { layout_.abandon(); }

  private:
    void ensure_layout(const program_table& programs);

    gfx::device gpu_;
    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
};

} // namespace khaoz::render
