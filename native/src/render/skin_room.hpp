#pragma once

#include "buffer_limits.hpp"
#include "skinned_rows.hpp"

namespace khaoz::render {

// The bones or the deformed vertices that the skins of a view put into one buffer. Both take 64 bytes.
class skin_room {
  public:
    explicit skin_room(bool on_cpu) noexcept : on_cpu_(on_cpu) {}

    // What a skin puts there: its vertices when the CPU deforms it, and the given bones otherwise.
    [[nodiscard]] uint64_t wanted(const skinned_mesh_facts& mesh, uint32_t bones) const noexcept {
        if (!on_cpu_)
            return bones;
        return mesh.rest == nullptr ? 0 : mesh.rest->vertices().size();
    }
    [[nodiscard]] uint64_t left() const noexcept { return items_left(item_bytes, taken_); }
    // Takes the items if they fit.
    [[nodiscard]] bool take(uint64_t items) noexcept {
        if (items > left())
            return false;
        taken_ += items;
        return true;
    }

  private:
    static constexpr uint32_t item_bytes = sizeof(deformed_vertex);
    static_assert(item_bytes == sizeof(khaoz_render_bone_matrix));

    uint64_t taken_{};
    bool on_cpu_;
};

} // namespace khaoz::render
