#pragma once

#include "frame_packet.hpp"

#include <array>
#include <cstring>
#include <limits>

namespace khaoz::render {

enum class packet_block_revision : uint8_t { untracked, payload_changes };

struct frame_packet_block {
    khaoz_render_block_kind kind;
    uint32_t stride;
    void (*read)(frame_packet&, std::span<const std::byte>) noexcept;
    uint32_t alignment{KHAOZ_RENDER_PACKET_ALIGNMENT};
    uint32_t min_count{1};
    uint32_t max_count{1};
    uint32_t count_multiple{1};
    bool required{};
    packet_block_revision revision{packet_block_revision::untracked};
};

template <auto Member> void read_packet_record(frame_packet& frame, std::span<const std::byte> bytes) noexcept {
    auto& record = frame.*Member;
    std::memcpy(&record, bytes.data(), sizeof(record));
}

inline constexpr std::array frame_packet_blocks{
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_FRAME_VIEW,
                       .stride = sizeof(khaoz_render_frame_view),
                       .read = read_packet_record<&frame_packet::view>,
                       .required = true},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_RIGID_INSTANCES,
                       .stride = sizeof(khaoz_render_rigid_instance),
                       .read =
                           [](frame_packet& frame, std::span<const std::byte> bytes) noexcept {
                               frame.rigid = bytes;
                               frame.results.rigid_instance_count =
                                   static_cast<uint32_t>(bytes.size() / sizeof(khaoz_render_rigid_instance));
                           },
                       .min_count = 0,
                       .max_count = std::numeric_limits<uint32_t>::max()},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_POST_SETTINGS,
                       .stride = sizeof(khaoz_render_post_settings),
                       .read = read_packet_record<&frame_packet::post>,
                       .revision = packet_block_revision::payload_changes},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_QUALITY_SETTINGS,
                       .stride = sizeof(khaoz_render_quality_settings),
                       .read = read_packet_record<&frame_packet::quality>,
                       .revision = packet_block_revision::payload_changes},
    frame_packet_block{.kind = KHAOZ_RENDER_BLOCK_REQUIRED_FEATURES,
                       .stride = sizeof(khaoz_render_required_features),
                       .read = read_packet_record<&frame_packet::required_features>},
    frame_packet_block{
        .kind = KHAOZ_RENDER_BLOCK_DISPLAY_LINES,
        .stride = sizeof(khaoz_render_line_vertex),
        .read = [](frame_packet& frame, std::span<const std::byte> bytes) noexcept { frame.lines = bytes; },
        .min_count = 0,
        .max_count = std::numeric_limits<uint32_t>::max(),
        .count_multiple = 2},
};

} // namespace khaoz::render
