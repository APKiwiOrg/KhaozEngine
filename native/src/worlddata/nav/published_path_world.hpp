#pragma once

#include "path_world.hpp"

#include <mutex>
#include <utility>

namespace khaoz::worlddata::nav {

/// The newest list of a path world, for any thread to take.
class published_path_world {
  public:
    explicit published_path_world(std::shared_ptr<const path_world> initial) : newest_(std::move(initial)) {}

    [[nodiscard]] std::shared_ptr<const path_world> current() const noexcept {
        const std::scoped_lock lock(mutex_);
        return newest_;
    }
    /// Leaves the list before it in its place, for the caller to release.
    void exchange(std::shared_ptr<const path_world>& next_list) noexcept {
        const std::scoped_lock lock(mutex_);
        newest_.swap(next_list);
    }

  private:
    mutable std::mutex mutex_;
    std::shared_ptr<const path_world> newest_;
};

} // namespace khaoz::worlddata::nav
