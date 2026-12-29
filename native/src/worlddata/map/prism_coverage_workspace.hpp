#pragma once

#include "membership_byte_request.hpp"

#include <algorithm>
#include <cstddef>
#include <exception>
#include <utility>

namespace khaoz::worlddata::map::prism_coverage {

struct exhausted_workspace final : std::exception {};

class workspace {
  public:
    workspace(std::size_t available, membership_byte_refusal& refusal) noexcept
        : initial_(available), remaining_(available), refusal_(refusal) {}

    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

    class charge {
      public:
        explicit charge(workspace& owner) noexcept : owner_(owner) {}
        charge(const charge&) = delete;
        charge(charge&& other) noexcept : owner_(other.owner_), bytes_(std::exchange(other.bytes_, 0)) {}
        charge& operator=(const charge&) = delete;
        ~charge() { release(bytes_); }

        void reserve(std::size_t count, std::size_t stride = 1) {
            if (!try_reserve(count, stride))
                throw exhausted_workspace{};
        }

        [[nodiscard]] bool try_reserve(std::size_t count, std::size_t stride = 1) noexcept {
            if (!reserve_membership_bytes(count, stride, owner_.remaining_, &owner_.refusal_))
                return false;
            bytes_ += count * stride;
            owner_.peak_ = std::max(owner_.peak_, owner_.initial_ - owner_.remaining_);
            return true;
        }

        void release(std::size_t bytes) noexcept {
            owner_.remaining_ += bytes;
            owner_.refusal_.refund(bytes);
            bytes_ -= bytes;
        }

        void keep(std::size_t bytes) noexcept { release(bytes_ - bytes); }

        void kernel(std::size_t vertices, std::size_t rows = 0) { reserve(4096 + 4096 * vertices + 256 * rows); }

      private:
        workspace& owner_;
        std::size_t bytes_ = 0;
    };

  private:
    std::size_t initial_;
    std::size_t remaining_;
    membership_byte_refusal& refusal_;
    std::size_t peak_ = 0;
};

} // namespace khaoz::worlddata::map::prism_coverage
