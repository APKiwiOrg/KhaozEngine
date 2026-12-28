#pragma once

#include "frame_packet_blocks.hpp"

namespace khaoz::render {

struct block_range {
    uint32_t index{KHAOZ_RENDER_PACKET_NO_BLOCK};
    khaoz_render_packet_block block{};

    uint64_t end() const noexcept { return uint64_t{block.offset} + block.size; }

    bool overlaps(const block_range& other) const noexcept {
        return block.size != 0 && other.block.size != 0 && block.offset < other.end() && other.block.offset < end();
    }
};

using block_ranges = std::array<block_range, frame_packet_blocks.size()>;

struct frame_packet_layout {
    std::span<const std::byte> bytes;
    block_ranges ranges{};
    std::array<std::size_t, frame_packet_blocks.size()> table_order{};
    uint32_t block_count{};

    std::span<const std::size_t> slots() const noexcept { return std::span{table_order}.first(block_count); }

    std::span<const std::byte> payload(const khaoz_render_packet_block& block) const noexcept {
        return bytes.subspan(block.offset, block.size);
    }
};

bool read_frame_packet_layout(const void* packet, uint32_t size, frame_packet_layout& layout,
                              khaoz_render_refusal& refusal) noexcept;

bool read_packet_environment(std::span<const std::byte> payload, uint32_t index,
                             khaoz_render_environment_settings& environment, khaoz_render_refusal& refusal) noexcept;

} // namespace khaoz::render
