#pragma once

#include "foliage_batch_lookup.hpp"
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

// A slot per submission, and the patches of live batches that the camera sees in submission order.
struct foliage_images {
    std::vector<foliage_slot> slots;
    std::vector<khaoz_render_foliage_draw> draws;
    std::vector<khaoz_render_resource_token> batches; // Of each draw.
    bool queued{};
    bool supported{};

    void pack(const frame_packet& packet);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
    // The batch a draw was packed with, or no token once it is gone. Another batch can hold its key by then.
    [[nodiscard]] foliage_batch_view packed_batch(std::size_t draw, foliage_batch_lookup published) const noexcept;
};

// The slot of a record that finds no history: the submission stands where the one of the frame before stood.
void repeat_submission(khaoz_render_foliage_uniforms& uniforms) noexcept;

} // namespace khaoz::render
