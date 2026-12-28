#pragma once

#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::worlddata::map {

struct membership_byte_request {
    std::uint64_t asked;
    std::size_t remaining;
};

using membership_byte_refusal = std::optional<membership_byte_request>;

[[nodiscard]] inline bool reserve_membership_bytes(std::size_t count, std::size_t stride, std::size_t& remaining,
                                                   membership_byte_refusal* refusal = nullptr) noexcept {
    if (count > remaining / stride) {
        if (refusal != nullptr) {
            constexpr auto maximum = std::numeric_limits<std::uint64_t>::max();
            const auto asked = count > maximum / stride ? maximum : std::uint64_t{count} * stride;
            *refusal = membership_byte_request{asked, remaining};
        }
        return false;
    }
    remaining -= count * stride;
    return true;
}

} // namespace khaoz::worlddata::map
