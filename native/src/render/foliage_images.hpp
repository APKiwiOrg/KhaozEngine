#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

struct frame_packet;

// The dynamic offsets of D3D11 constant buffers step in 256 bytes, so a slot takes two steps.
struct foliage_slot {
    khaoz_render_foliage_uniforms uniforms{};
    std::array<std::byte, 224> unread{};
};

static_assert(sizeof(khaoz_render_foliage_uniforms) == 288);
static_assert(sizeof(foliage_slot) == 512);

// A slot per submission, and the patches of live batches in submission order: those the camera sees, and all that cast.
struct foliage_images {
    std::vector<foliage_slot> slots;
    std::vector<khaoz_render_foliage_draw> draws;
    std::vector<khaoz_render_foliage_draw> casters;
    bool queued{};
    bool supported{};

    void pack(const frame_packet& packet);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

// The slot of a record that finds no history: the submission stands where the one of the frame before stood.
void repeat_submission(khaoz_render_foliage_uniforms& uniforms) noexcept;

} // namespace khaoz::render
