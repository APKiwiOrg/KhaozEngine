#pragma once

#include "block.hpp"
#include "change_set.hpp"

#include <memory>
#include <span>
#include <utility>

namespace khaoz::worlddata {

struct cached_product;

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

  private:
    friend class document;
    friend class product_cache;
    friend std::vector<change_entry> diff(const version& from, const version& to);
    friend uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

    struct lineage;
    struct block_state {
        version_entry entry;
        change_cause cause;
    };

    version(std::shared_ptr<const lineage> owner, uint64_t generation, std::vector<block_state> states);

    static std::shared_ptr<const version> initial();
    std::shared_ptr<const version> successor(uint64_t generation, std::vector<block_state> states) const;
    void retain_product(const std::shared_ptr<const cached_product>& product,
                        std::vector<std::shared_ptr<const version>>& observed) const;

    std::shared_ptr<const lineage> owner_;
    uint64_t generation_;
    std::vector<block_state> states_;
    std::vector<version_entry> entries_;
    mutable std::vector<std::shared_ptr<const cached_product>> products_;
};

class version_lease {
  public:
    version_lease() = default;
    version_lease(version_lease&&) noexcept = default;
    version_lease& operator=(version_lease&&) noexcept = default;

    const version* get() const noexcept { return snapshot_.get(); }
    const version* operator->() const noexcept { return get(); }
    const version& operator*() const noexcept { return *snapshot_; }

  private:
    friend class document;

    explicit version_lease(std::shared_ptr<const version> snapshot) noexcept : snapshot_(std::move(snapshot)) {}

    std::shared_ptr<const version> snapshot_;
};

} // namespace khaoz::worlddata
