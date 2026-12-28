#pragma once

#include "block.hpp"
#include "change_set.hpp"

#include <atomic>
#include <cstdint>
#include <memory>
#include <span>
#include <utility>

namespace khaoz::worlddata {

struct version_entry {
    block_key key;
    const block* value;
    uint64_t generation;
};

class version {
  public:
    ~version();
    version(const version&) = delete;
    version& operator=(const version&) = delete;

    uint64_t generation() const noexcept { return generation_; }
    const block* find(block_key key) const;
    std::span<const version_entry> entries() const noexcept { return entries_; }
    /// The newest change of all blocks that share the area and the kind of the key, removed ones included, or zero.
    uint64_t newest_change(block_key any) const;

    /// Facts that a reader has proved about this version. The store knows no meaning of a bit.
    // Relaxed, because a bit publishes no data. Its reader already holds the whole version.
    bool remembers(uint32_t facts) const noexcept { return (facts_.load(std::memory_order_relaxed) & facts) == facts; }
    void remember(uint32_t facts) const noexcept { facts_.fetch_or(facts, std::memory_order_relaxed); }

  private:
    friend class document;
    friend class product_cache;
    friend std::vector<change_entry> diff(const version& from, const version& to);
    friend uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

    struct lineage {};
    struct block_state {
        version_entry entry;
        change_cause cause;
    };

    version(std::shared_ptr<const lineage> owner, uint64_t generation, std::vector<block_state> states);

    std::shared_ptr<const lineage> owner_;
    uint64_t generation_;
    std::vector<block_state> states_;
    std::vector<version_entry> entries_;
    mutable std::atomic_uint32_t facts_{0};
    // Set before lease_current can give the version out, and never cleared. Relaxed, like facts_.
    mutable std::atomic_bool shown_{false};
};

class version_lease {
  public:
    version_lease() = default;
    explicit version_lease(std::shared_ptr<const version> snapshot) noexcept : snapshot_(std::move(snapshot)) {}
    version_lease(version_lease&&) noexcept = default;
    version_lease& operator=(version_lease&&) noexcept = default;

    const version* get() const noexcept { return snapshot_.get(); }
    const version* operator->() const noexcept { return get(); }
    const version& operator*() const noexcept { return *snapshot_; }

  private:
    std::shared_ptr<const version> snapshot_;
};

} // namespace khaoz::worlddata
