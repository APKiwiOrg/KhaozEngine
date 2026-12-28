#include "abi/last_error.hpp"
#include "frame_packet_layout.hpp"

namespace {

uint64_t hash_bytes(uint64_t hash, std::span<const std::byte> bytes) noexcept {
    for (auto value : bytes)
        hash = (hash ^ std::to_integer<uint8_t>(value)) * UINT64_C(1099511628211);
    return hash;
}

uint64_t hash_block(uint64_t hash, khaoz_render_block_kind kind, std::span<const std::byte> bytes) noexcept {
    const std::array prefix{static_cast<uint32_t>(kind), static_cast<uint32_t>(bytes.size())};
    hash = hash_bytes(hash, std::as_bytes(std::span{prefix}));
    return hash_bytes(hash, bytes);
}

bool digest_packet(const void* packet, uint32_t packet_size, uint64_t& digest, khaoz_render_refusal& refusal) noexcept {
    khaoz::render::frame_packet_layout layout{};
    if (!khaoz::render::read_frame_packet_layout(packet, packet_size, layout, refusal))
        return false;

    uint64_t value = UINT64_C(14695981039346656037);
    for (auto slot : layout.slots()) {
        const auto& range = layout.ranges[slot];
        const auto kind = khaoz::render::frame_packet_blocks[slot].kind;
        const auto payload = layout.payload(range.block);
        if (kind == KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS) {
            khaoz_render_environment_settings environment{};
            if (!khaoz::render::read_packet_environment(payload, range.index, environment, refusal))
                return false;
        }
        value = hash_block(value, kind, payload);
    }
    digest = value;
    return true;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_render_packet_digest(const void* packet, uint32_t packet_size, uint64_t* digest,
                                                   khaoz_render_refusal* refusal) {
    khaoz_render_refusal ignored{};
    auto& details = refusal == nullptr ? ignored : *refusal;
    details = {};
    if (digest == nullptr) {
        details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
        khaoz::abi::set_last_error("A renderer packet digest output pointer is required");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    *digest = 0;
    if (!digest_packet(packet, packet_size, *digest, details)) {
        khaoz::abi::set_last_error("The renderer frame packet is invalid");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return KHAOZ_OK;
}
