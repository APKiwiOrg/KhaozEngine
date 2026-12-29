#pragma once

#include "membership_byte_request.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <exception>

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
        charge& operator=(const charge&) = delete;
        ~charge() { owner_.remaining_ += bytes_; }

        void reserve(std::size_t count, std::size_t stride = 1) {
            if (!reserve_membership_bytes(count, stride, owner_.remaining_, &owner_.refusal_))
                throw exhausted_workspace{};
            bytes_ += count * stride;
            owner_.peak_ = std::max(owner_.peak_, owner_.initial_ - owner_.remaining_);
        }

        void keep(std::size_t bytes) noexcept {
            owner_.remaining_ += bytes_ - bytes;
            bytes_ = bytes;
        }

        void kernel(std::size_t vertices, std::size_t rows = 0) { reserve(4096 + 4096 * vertices + 256 * rows); }

        void candidates(std::size_t rows) { reserve(128 + 64 * std::bit_width(std::max(std::size_t{1}, rows))); }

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
