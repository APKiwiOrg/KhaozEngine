#pragma once

#include "../common/sha256.hpp"

#include <atomic>
#include <memory>

namespace khaoz::worlddata::tiles {

class region_digest_cache {
  public:
    region_digest_cache() = default;
    region_digest_cache(const region_digest_cache&) noexcept {}
    region_digest_cache& operator=(const region_digest_cache&) noexcept {
        delete value_.exchange(nullptr, std::memory_order_relaxed);
        return *this;
    }
    ~region_digest_cache() { delete value_.load(std::memory_order_relaxed); }

    template <class Make> [[nodiscard]] digest256 get(const Make& make) const {
        if (const auto* held = value_.load(std::memory_order_acquire))
            return *held;
        auto candidate = std::make_unique<digest256>(make());
        digest256* expected = nullptr;
        if (value_.compare_exchange_strong(expected, candidate.get(), std::memory_order_acq_rel,
                                           std::memory_order_acquire))
            return *candidate.release();
        return *expected;
    }

  private:
    mutable std::atomic<digest256*> value_{nullptr};
};

} // namespace khaoz::worlddata::tiles
