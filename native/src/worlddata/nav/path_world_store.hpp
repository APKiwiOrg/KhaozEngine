#pragma once

#include "path_world.hpp"

#include <atomic>
#include <memory_resource>
#include <mutex>

namespace khaoz::worlddata::nav {

class route_query;
class path_world_store;

enum class hold_kind : uint8_t { reader, search, route, drop };

struct old_block_counts {
    uint64_t bytes{}, blocks{}, readers{}, searches{}, routes{}, drops{}, waiting_changes{}, deferred_bytes{};
};

struct block_lifetime {
    std::weak_ptr<const block> facts;
    uint64_t since, until;
};

inline constexpr uint64_t default_old_block_bytes = KHAOZ_NAV_DEFAULT_OLD_BLOCK_BYTES;

class world_hold {
  public:
    ~world_hold();
    [[nodiscard]] bool changed() const noexcept { return changed_.load(std::memory_order_seq_cst); }
    [[nodiscard]] const std::shared_ptr<const path_world>& list() const noexcept { return list_; }
    [[nodiscard]] std::span<const std::shared_ptr<const block>> blocks() const noexcept { return blocks_; }
    [[nodiscard]] const std::shared_ptr<const path_world_store>& stream() const noexcept { return stream_; }
    [[nodiscard]] hold_kind kind() const noexcept { return kind_; }

  private:
    friend class world_budget;
    friend class path_world_store;

    hold_kind kind_{};
    uint32_t body_{};
    std::shared_ptr<const path_world_store> stream_;
    std::shared_ptr<const path_world> list_;
    std::vector<std::shared_ptr<const block>> blocks_;
    std::weak_ptr<route_query> search_;
    uint64_t order_{};
    std::atomic<bool> changed_{};
};

/// Counts retained block storage across the path worlds of a server.
class world_budget {
  public:
    explicit world_budget(uint64_t limit) : limit_(limit) {}
    [[nodiscard]] old_block_counts counts();
    [[nodiscard]] const std::shared_ptr<nav_retirement>& retirement() const noexcept { return retirement_; }
    void drain() const noexcept { retirement_->drain(); }

  private:
    friend class path_world_store;
    void record(const std::shared_ptr<world_hold>& held);
    class tally;
    [[nodiscard]] bool admit(path_world_store& stream, const path_world& next, std::span<const block_lifetime> removed);

    std::mutex mutex_;
    std::shared_ptr<std::pmr::synchronized_pool_resource> pins_ =
        std::make_shared<std::pmr::synchronized_pool_resource>();
    std::vector<std::weak_ptr<world_hold>> holds_;
    const uint64_t limit_;
    std::shared_ptr<nav_retirement> retirement_ = std::make_shared<nav_retirement>();
    uint64_t waiting_changes_{}, next_order_{1};
};

struct world_view;
struct raw_waypoint;

/// A publisher of immutable path world lists. The server's lock covers pin acquisition and publication.
class path_world_store : public std::enable_shared_from_this<path_world_store> {
  public:
    path_world_store(std::shared_ptr<world_budget> budget, std::shared_ptr<const path_world> initial)
        : budget_(std::move(budget)), current_(std::move(initial)) {}

    [[nodiscard]] std::shared_ptr<const path_world> current() const noexcept {
#if defined(__cpp_lib_atomic_shared_ptr)
        return current_.load(std::memory_order_acquire);
#else
        return std::atomic_load_explicit(&current_, std::memory_order_acquire);
#endif
    }
    [[nodiscard]] bool change(std::span<const std::shared_ptr<const block>> put, std::span<const block_place> remove);
    [[nodiscard]] world_view select(uint32_t body, uint32_t areas, const std::shared_ptr<route_query>& search = {},
                                    const world_view* previous = nullptr) const;
    [[nodiscard]] std::shared_ptr<world_hold> keep_route(const world_hold& searched, khaoz_nav_vector start,
                                                         std::span<const raw_waypoint> route) const;
    [[nodiscard]] bool route_is_current(const world_hold& route) const;
    void drain() const noexcept { budget_->drain(); }
    [[nodiscard]] std::shared_ptr<world_hold> keep_drop(const world_hold& route,
                                                        std::span<const block_place> places) const;

  private:
    friend class world_budget;
    friend class world_hold;

    std::mutex writer_;
    std::vector<block_lifetime> history_;
    std::shared_ptr<world_budget> budget_;
#if defined(__cpp_lib_atomic_shared_ptr)
    std::atomic<std::shared_ptr<const path_world>> current_;
#else
    std::shared_ptr<const path_world> current_;
#endif
};

/// A retained route releases its blocks on the mover's first step that sees a change.
class route_hold {
  public:
    explicit route_hold(std::shared_ptr<world_hold> held) : held_(std::move(held)) {}
    [[nodiscard]] bool newest();
    [[nodiscard]] std::shared_ptr<world_hold> drop(std::span<const block_place> places);

  private:
    std::mutex mutex_;
    std::shared_ptr<world_hold> held_;
};

} // namespace khaoz::worlddata::nav
