#pragma once

#include "buffer_limits.hpp"
#include "skinned_rows.hpp"

namespace khaoz::render {

// A world and a full palette, up to the next offset a draw can move to.
inline constexpr uint32_t previous_skin_bytes = 8448;

// What the skins of a view put into one buffer: a slot each when the vertex shader deforms them, or their vertices.
template <uint32_t slot_bytes> class skin_room {
  public:
    explicit skin_room(bool on_cpu) noexcept
        : item_bytes_(on_cpu ? uint32_t{sizeof(deformed_vertex)} : slot_bytes), on_cpu_(on_cpu) {}

    [[nodiscard]] uint64_t wanted(const skinned_mesh_facts& mesh) const noexcept {
        if (!on_cpu_)
            return 1;
        return mesh.rest == nullptr ? 0 : mesh.rest->vertices().size();
    }
    [[nodiscard]] uint64_t left() const noexcept { return items_left(item_bytes_, taken_); }
    // Takes the items if they fit.
    [[nodiscard]] bool take(uint64_t items) noexcept {
        if (items > left())
            return false;
        taken_ += items;
        return true;
    }

  private:
    uint64_t taken_{};
    uint32_t item_bytes_;
    bool on_cpu_;
};

} // namespace khaoz::render
