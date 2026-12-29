#pragma once

#include "membership_byte_request.hpp"

#include <algorithm>
#include <cstddef>
#include <exception>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map::prism_coverage {

struct exhausted_workspace final : std::exception {};

class workspace {
  public:
    workspace(std::size_t available, membership_byte_refusal& refusal,
              scene_acquisition_admission* scene = nullptr) noexcept
        : initial_(available), remaining_(available), refusal_(refusal), scene_(scene) {}

    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

    class cache_charge {
      public:
        cache_charge(workspace& owner, void* context, void (*discard)(void*) noexcept)
            : owner_(owner), context_(context), discard_(discard) {
            if (owner_.scene_)
                optional_.emplace(*owner_.scene_, this, revoke);
            owner_.cache_ = this;
        }
        cache_charge(const cache_charge&) = delete;
        cache_charge& operator=(const cache_charge&) = delete;
        ~cache_charge() {
            if (owner_.cache_ == this)
                owner_.cache_ = nullptr;
        }

        [[nodiscard]] bool try_reserve(std::size_t bytes) {
            if (owner_.cache_ != this || bytes > owner_.remaining_ - bytes_ ||
                (optional_ && !optional_->try_reserve(bytes)))
                return false;
            bytes_ += bytes;
            owner_.observe();
            return true;
        }

        [[nodiscard]] std::size_t bytes() const noexcept { return bytes_; }

        void drop() noexcept {
            optional_.reset();
            revoke(this);
        }

      private:
        static void revoke(void* state) noexcept {
            auto& cache = *static_cast<cache_charge*>(state);
            if (cache.owner_.cache_ != &cache)
                return;
            cache.owner_.cache_ = nullptr;
            cache.bytes_ = 0;
            cache.discard_(cache.context_);
        }

        workspace& owner_;
        void* context_;
        void (*discard_)(void*) noexcept;
        std::optional<scene_acquisition_admission::optional_workspace> optional_;
        std::size_t bytes_ = 0;
    };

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
            if (owner_.cache_ && count > (owner_.remaining_ - owner_.cache_->bytes()) / stride)
                owner_.cache_->drop();
            if (!reserve_membership_bytes(count, stride, owner_.remaining_, &owner_.refusal_))
                return false;
            bytes_ += count * stride;
            owner_.observe();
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
    void observe() noexcept { peak_ = std::max(peak_, initial_ - remaining_ + (cache_ ? cache_->bytes() : 0)); }

    std::size_t initial_;
    std::size_t remaining_;
    membership_byte_refusal& refusal_;
    scene_acquisition_admission* scene_;
    cache_charge* cache_ = nullptr;
    std::size_t peak_ = 0;
};

} // namespace khaoz::worlddata::map::prism_coverage
