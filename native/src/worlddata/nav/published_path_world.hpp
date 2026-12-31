#pragma once

#include "path_world.hpp"

#include <utility>

namespace khaoz::worlddata::nav {

/// Takes ownership of the current immutable list without taking a publication lock.
class published_path_world {
    struct readers {
        std::atomic<std::size_t> copying{};
    };

    struct revision : retired_nav {
        revision(std::shared_ptr<const path_world> owned, std::shared_ptr<readers> active_reads)
            : list(std::move(owned)), active(std::move(active_reads)) {
            destroy = [](retired_nav* base) noexcept { delete static_cast<revision*>(base); };
            ready = [](const retired_nav* base) noexcept {
                return static_cast<const revision*>(base)->active->copying.load(std::memory_order_seq_cst) == 0;
            };
        }

        std::shared_ptr<const path_world> list;
        std::shared_ptr<readers> active;
    };

  public:
    explicit published_path_world(std::shared_ptr<const path_world> initial)
        : newest_(prepare(std::move(initial)).release()) {}

    ~published_path_world() { delete newest_.load(std::memory_order_relaxed); }
    published_path_world(const published_path_world&) = delete;
    published_path_world& operator=(const published_path_world&) = delete;

    [[nodiscard]] std::shared_ptr<const path_world> current() const noexcept {
        // A retired revision stays on the loader's queue until every concurrent copy is safe.
        active_->copying.fetch_add(1, std::memory_order_seq_cst);
        auto snapshot = newest_.load(std::memory_order_seq_cst)->list;
        active_->copying.fetch_sub(1, std::memory_order_seq_cst);
        return snapshot;
    }

    [[nodiscard]] std::unique_ptr<revision> prepare(std::shared_ptr<const path_world> next_list) const {
        return std::make_unique<revision>(std::move(next_list), active_);
    }

    void publish(std::unique_ptr<revision> prepared, nav_retirement& queue) noexcept {
        auto* previous = newest_.exchange(prepared.release(), std::memory_order_seq_cst);
        queue.put(previous, sizeof(revision));
    }

  private:
    std::shared_ptr<readers> active_ = std::make_shared<readers>();
    std::atomic<revision*> newest_;
};

} // namespace khaoz::worlddata::nav
