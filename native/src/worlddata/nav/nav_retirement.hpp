#pragma once

#include <atomic>
#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::nav {

/// The names carry the suffix because MSVC refuses a local in a derived class that hides one.
struct retired_nav {
    retired_nav* next_retired{};
    void (*destroy_retired)(retired_nav*) noexcept {};
    uint64_t retired_bytes{};
};

/// Pending storage for a loader to destroy outside the publication locks.
class nav_retirement {
  public:
    ~nav_retirement();
    void put(retired_nav* object, uint64_t storage) noexcept;
    void drain() noexcept;
    [[nodiscard]] bool collecting() const noexcept;
    [[nodiscard]] uint64_t bytes() const noexcept { return bytes_.load(std::memory_order_relaxed); }

  private:
    std::atomic<retired_nav*> pending_{};
    std::atomic<uint64_t> bytes_{};
};

/// Defers blocks whose last reference is released while giving up a route or a drop.
class block_retirement_scope {
  public:
    explicit block_retirement_scope(nav_retirement& queue) noexcept;
    ~block_retirement_scope();
    block_retirement_scope(const block_retirement_scope&) = delete;
    block_retirement_scope& operator=(const block_retirement_scope&) = delete;

    [[nodiscard]] static nav_retirement* current() noexcept;

  private:
    nav_retirement* previous_;
};

template <class T, class FindQueue> std::shared_ptr<T> retire_nav(T* value, FindQueue queue) {
    std::unique_ptr<T> pending(value);
    value->destroy_retired = [](retired_nav* base) noexcept { delete static_cast<T*>(base); };
    return std::shared_ptr<T>(pending.release(), [queue = std::move(queue)](T* object) noexcept {
        if (const auto retirement = queue(); retirement && !retirement->collecting())
            retirement->put(object, object->storage_bytes());
        else
            object->destroy_retired(object);
    });
}

} // namespace khaoz::worlddata::nav
