#pragma once

#include "refusal.hpp"

#include <optional>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_patch_encoded_bytes = 1'048'576;
inline constexpr std::size_t max_patch_json_depth = 16;

[[nodiscard]] inline refusal patch_payload_limit() noexcept {
    return refusal(refusal_reason::work_capacity_exceeded)
        .budget("SurfacePatchEncodedBytes")
        .limit(max_patch_encoded_bytes);
}

[[nodiscard]] inline std::optional<refusal> check_patch_encoded_size(std::size_t size) noexcept {
    if (size <= max_patch_encoded_bytes)
        return std::nullopt;
    constexpr auto max_count = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    return patch_payload_limit().actual_byte_count(static_cast<std::int64_t>(std::min<std::uint64_t>(size, max_count)));
}

} // namespace khaoz::worlddata::map
