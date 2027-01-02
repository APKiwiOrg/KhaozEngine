#pragma once

#include "published_path_world.hpp"

#include <atomic>
#include <memory_resource>
#include <mutex>
#include <optional>

namespace khaoz::worlddata::nav {

class route_query;
class path_world_store;

enum class hold_kind : uint8_t { search, route, drop };

struct old_block_counts {
    uint64_t bytes{}, blocks{}, searches{}, routes{}, drops{}, waiting_changes{}, deferred_bytes{};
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
    [[nodiscard]] uint32_t body() const noexcept { return body_; }

  private:
    friend class world_budget;
    friend class old_block_tally;
    friend class world_change;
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
    friend class world_change;
    /// Under the server's lock.
    void record(const std::shared_ptr<world_hold>& held);
    /// Under the counting lock.
    void take_arrivals();

    const uint64_t limit_;
    std::shared_ptr<nav_retirement> retirement_ = std::make_shared<nav_retirement>();
    std::shared_ptr<std::pmr::synchronized_pool_resource> pins_ =
        std::make_shared<std::pmr::synchronized_pool_resource>();

    /// The server's lock. The tick takes it, so nothing is counted or freed under it.
    std::mutex mutex_;
    std::vector<std::weak_ptr<world_hold>> arrived_;
    uint64_t next_order_{1};

    /// The loaders' lock around one count, taken before the server's.
    std::mutex counting_;
    std::vector<std::weak_ptr<world_hold>> holds_, taken_;
    uint64_t waiting_changes_{};
};

struct world_view;
struct raw_waypoint;

/// A publisher of immutable path world lists. The server's lock covers a new hold and a publication.
class path_world_store : public std::enable_shared_from_this<path_world_store> {
  public:
    path_world_store(std::shared_ptr<world_budget> budget, std::shared_ptr<const path_world> initial)
        : budget_(std::move(budget)), current_(std::move(initial)) {}

    [[nodiscard]] std::shared_ptr<const path_world> current() const noexcept { return current_.current(); }
    [[nodiscard]] bool change(std::span<const std::shared_ptr<const block>> put, std::span<const block_place> remove);
    [[nodiscard]] world_view select(uint32_t body, uint32_t areas, const std::shared_ptr<route_query>& search = {},
                                    const world_view* previous = nullptr) const;
    [[nodiscard]] std::shared_ptr<world_hold> keep_route(const world_hold& searched, khaoz_nav_vector start,
                                                         std::span<const raw_waypoint> route,
                                                         bool goes_back = false) const;
    [[nodiscard]] bool route_is_current(const world_hold& route) const;
    void drain() const noexcept { budget_->drain(); }
    [[nodiscard]] std::shared_ptr<world_hold> keep_drop(const world_hold& route,
                                                        std::span<const block_place> places) const;

  private:
    friend class old_block_tally;
    friend class world_change;
    friend class world_hold;

    std::mutex writer_;
    std::vector<block_lifetime> history_;
    std::shared_ptr<world_budget> budget_;
    published_path_world current_;
};

/// A retained route releases its blocks on the mover's first step that sees a change.
class route_hold {
  public:
    explicit route_hold(std::shared_ptr<world_hold> held) : held_(std::move(held)) {}
    [[nodiscard]] bool newest();
    /// Nothing when the route has let go. An empty hold when it does not have one of the places.
    [[nodiscard]] std::optional<std::shared_ptr<world_hold>> drop(std::span<const block_place> places);

  private:
    std::mutex mutex_;
    std::shared_ptr<world_hold> held_;
};

} // namespace khaoz::worlddata::nav
