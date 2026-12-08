#pragma once

#include <atomic>
#include <cstdint>

namespace khaoz::worlddata {

class block {
  public:
    virtual ~block() = default;

    uint64_t generation() const noexcept { return generation_; }

  protected:
    block() = default;
    block(const block&) noexcept {}
    block& operator=(const block&) noexcept { return *this; }

  private:
    friend class document;
    friend class version;

    void retain() const noexcept { references_.fetch_add(1, std::memory_order_relaxed); }
    void release() const noexcept {
        if (references_.fetch_sub(1, std::memory_order_acq_rel) == 1)
            delete this;
    }

    mutable std::atomic_uint64_t references_{1};
    uint64_t generation_ = 0;
};

} // namespace khaoz::worlddata
