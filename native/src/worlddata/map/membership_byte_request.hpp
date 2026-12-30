#pragma once

#include "filled.hpp"
#include "scene_acquisition_admission.hpp"

#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::worlddata::map {

struct membership_byte_request {
    std::uint64_t asked;
    std::size_t remaining;
    std::optional<std::pair<std::uint64_t, std::uint64_t>> scene_demand{};
};

class membership_byte_refusal {
  public:
    void follow(scene_acquisition_admission::workspace* memory, std::size_t available) noexcept {
        memory_ = memory;
        local_budget_ = available;
        initial_ = memory ? memory->bytes() : 0;
    }

    [[nodiscard]] bool tracks_scene() const noexcept { return memory_ != nullptr; }

    [[nodiscard]] bool before_reserve(std::size_t asked, std::size_t remaining) noexcept;
    void refund(std::size_t bytes) noexcept {
        if (memory_)
            memory_->release(bytes);
    }

    membership_byte_refusal& operator=(membership_byte_request request) noexcept {
        issue_ = request;
        return *this;
    }
    [[nodiscard]] explicit operator bool() const noexcept { return issue_.has_value(); }
    [[nodiscard]] const membership_byte_request& operator*() const noexcept { return filled(issue_); }

  private:
    std::optional<membership_byte_request> issue_;
    scene_acquisition_admission::workspace* memory_ = nullptr;
    std::size_t local_budget_ = 0;
    std::uint64_t initial_ = 0;
};

[[nodiscard]] inline const membership_byte_request& filled(const membership_byte_refusal& slot) noexcept {
    return *slot;
}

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
    const auto asked = count * stride;
    if (refusal != nullptr && refusal->tracks_scene() && !refusal->before_reserve(asked, remaining))
        return false;
    remaining -= asked;
    return true;
}

} // namespace khaoz::worlddata::map
