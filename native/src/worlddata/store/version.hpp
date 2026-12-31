#pragma once

#include "block.hpp"
#include "change_set.hpp"
#include "ordered_table.hpp"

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
    struct block_state {
        block_state(version_entry row, change_cause why, uint32_t flags) noexcept;
        block_state(const block_state& other) noexcept;
        block_state(block_state&& other) noexcept;
        block_state& operator=(block_state other) noexcept;
        ~block_state();

        version_entry entry;
        change_cause cause;
        uint32_t candidates;
    };

    struct state_traits {
        static block_key key(const block_state& state) noexcept { return state.entry.key; }
        static table_summary summarize(const block_state& state) noexcept {
            return {state.entry.value ? 1U : 0U, state.entry.generation, state.candidates};
        }
    };

    using state_table = ordered_table<block_state, state_traits>;

  public:
    version(const version&) = delete;
    version& operator=(const version&) = delete;

    class entry_range {
      public:
        class iterator {
          public:
            using iterator_category = std::forward_iterator_tag;
            using value_type = version_entry;
            using difference_type = std::ptrdiff_t;
            using reference = const version_entry&;
            using pointer = const version_entry*;

            iterator() noexcept = default;
            explicit iterator(state_table::iterator position) noexcept : position_(position) {}
            const version_entry& operator*() const noexcept { return position_->entry; }
            const version_entry* operator->() const noexcept { return &**this; }
            bool operator==(const iterator&) const noexcept = default;

            iterator& operator++() noexcept {
                ++position_;
                return *this;
            }

            iterator operator++(int) noexcept {
                auto old = *this;
                ++*this;
                return old;
            }

          private:
            state_table::iterator position_;
        };

        entry_range() noexcept = default;
        [[nodiscard]] iterator begin() const noexcept {
            return table_ ? iterator(table_->begin(first_, last_)) : end();
        }
        [[nodiscard]] iterator end() const noexcept { return {}; }
        [[nodiscard]] std::size_t size() const noexcept { return table_ ? table_->summary(first_, last_).size : 0; }
        [[nodiscard]] bool empty() const noexcept { return size() == 0; }
        [[nodiscard]] const version_entry& front() const noexcept { return *begin(); }
        [[nodiscard]] std::size_t rank(block_key key) const noexcept {
            const auto* found = table_->find(key);
            return table_->summary(first_, key).size - (found && found->entry.value ? 1U : 0U);
        }

      private:
        friend class version;
        entry_range(const state_table& table, block_key first, block_key last) noexcept
            : table_(&table), first_(first), last_(last) {}

        const state_table* table_ = nullptr;
        block_key first_{}, last_{};
    };

    uint64_t generation() const noexcept { return generation_; }
    const block* find(block_key key) const;
    /// The candidate bits that a writer set for a block, every bit when it set none, or zero without the block.
    uint32_t candidates(block_key key) const;
    entry_range entries() const noexcept { return {states_, first_block_key, last_block_key}; }
    entry_range entries(block_key kind) const noexcept {
        return {states_, kind_boundary(kind, first_block_key), kind_boundary(kind, last_block_key)};
    }
    /// The newest change of all blocks that share the area and the kind of the key, removed ones included, or zero.
    uint64_t newest_change(block_key any) const;

    /// Facts that a reader has proved about this version. The store knows no meaning of a bit.
    // Relaxed, because a bit publishes no data. Its reader already holds the whole version.
    bool remembers(uint32_t facts) const noexcept { return (facts_.load(std::memory_order_relaxed) & facts) == facts; }
    void remember(uint32_t facts) const noexcept { facts_.fetch_or(facts, std::memory_order_relaxed); }

    template <class Predicate>
    const version_entry* first_candidate(block_key kind, uint32_t candidates, const Predicate& predicate) const {
        const auto* state =
            states_.first_matching(kind_boundary(kind, first_block_key), kind_boundary(kind, last_block_key),
                                   candidates, [&](const block_state& row) { return predicate(row.entry); });
        return state ? &state->entry : nullptr;
    }

    template <class Predicate>
    const version_entry* first_unproved(block_key kind, unsigned slot, uint64_t stamp, uint32_t candidates,
                                        const Predicate& proof) const {
        const auto* state =
            states_.first_unproved(kind_boundary(kind, first_block_key), kind_boundary(kind, last_block_key), slot,
                                   stamp, candidates, [&](const block_state& row) { return proof(row.entry); });
        return state ? &state->entry : nullptr;
    }

  private:
    friend class document;
    friend class product_cache;
    friend std::vector<change_entry> diff(const version& from, const version& to);
    friend uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

    struct lineage {};

    version(std::shared_ptr<const lineage> owner, uint64_t generation, state_table states) noexcept;

    std::shared_ptr<const lineage> owner_;
    uint64_t generation_;
    state_table states_;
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
