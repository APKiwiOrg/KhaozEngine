#pragma once

#include "admission.hpp"

#include <bit>
#include <mutex>
#include <stdexcept>

namespace khaoz::worlddata::tiles {

class resident_order {
    struct ordered_region {
        block_key key;
        region_coord coord;
    };

    struct region_place {
        block_key key;
        block_key place;
    };

    using sequence = ordered_table<ordered_region>;

  public:
    resident_order() = default;
    resident_order(const resident_order& other) noexcept : sequence_(other.sequence_), places_(other.places_) {}
    resident_order& operator=(const resident_order&) = delete;

    using iterator = sequence::iterator;
    [[nodiscard]] iterator begin() const noexcept { return sequence_.begin(); }
    [[nodiscard]] std::size_t size() const noexcept { return sequence_.summary().size; }

    [[nodiscard]] region_coord at(std::size_t index) const noexcept { return sequence_.row_at_rank(index).coord; }

    [[nodiscard]] std::optional<block_key> position_of(region_coord coord) const noexcept {
        const auto* found = places_.find(tile_key(region_kind, coord));
        return found ? std::optional(found->place) : std::nullopt;
    }

    void append(region_coord coord, uint64_t generation, uint32_t rank) {
        const auto key = tile_key(region_kind, coord);
        if (places_.find(key))
            throw std::logic_error("A region already holds a place in the resident order");
        constexpr uint32_t sign = uint32_t{1} << 31u;
        const block_key place{0, 0, std::bit_cast<int32_t>(static_cast<uint32_t>(generation >> 32u) ^ sign),
                              std::bit_cast<int32_t>(static_cast<uint32_t>(generation) ^ sign), rank};
        sequence_.set({place, coord});
        places_.set({key, place});
    }

    void erase(region_coord coord) {
        const auto key = tile_key(region_kind, coord);
        if (const auto* found = places_.find(key)) {
            sequence_.erase(found->place);
            places_.erase(key);
        }
    }

    [[nodiscard]] std::span<const region_coord> contiguous() const {
        std::call_once(flattened_, [&] {
            std::vector<region_coord> flat;
            flat.reserve(size());
            for (auto row = begin(); row != sequence_.end(); ++row)
                flat.push_back(row->coord);
            flat_ = std::move(flat);
        });
        return flat_;
    }

  private:
    sequence sequence_;
    ordered_table<region_place> places_;
    mutable std::once_flag flattened_;
    mutable std::vector<region_coord> flat_;
};

class resident_order_view {
  public:
    class iterator {
      public:
        using iterator_category = std::forward_iterator_tag;
        using value_type = region_coord;
        using difference_type = std::ptrdiff_t;
        using reference = const region_coord&;
        using pointer = const region_coord*;

        iterator() noexcept = default;
        explicit iterator(const region_coord* at) noexcept : flat_(at) {}
        explicit iterator(resident_order::iterator position) noexcept : ordered_(position) {}

        [[nodiscard]] reference operator*() const noexcept { return flat_ ? *flat_ : ordered_->coord; }
        [[nodiscard]] pointer operator->() const noexcept { return &**this; }
        [[nodiscard]] bool operator==(const iterator&) const noexcept = default;

        iterator& operator++() noexcept {
            if (flat_)
                ++flat_;
            else
                ++ordered_;
            return *this;
        }

        iterator operator++(int) noexcept {
            auto previous = *this;
            ++*this;
            return previous;
        }

      private:
        const region_coord* flat_ = nullptr;
        resident_order::iterator ordered_;
    };

    resident_order_view() noexcept = default;
    resident_order_view(const resident_order& order) noexcept : ordered_(&order) {}
    resident_order_view(std::span<const region_coord> order) noexcept : flat_(order) {}

    [[nodiscard]] iterator begin() const noexcept {
        return ordered_ ? iterator(ordered_->begin()) : iterator(flat_.data());
    }
    [[nodiscard]] iterator end() const noexcept {
        return ordered_ ? iterator{} : iterator(flat_.empty() ? flat_.data() : flat_.data() + flat_.size());
    }
    [[nodiscard]] bool empty() const noexcept { return size() == 0; }
    [[nodiscard]] std::size_t size() const noexcept { return ordered_ ? ordered_->size() : flat_.size(); }
    [[nodiscard]] const resident_order* indexed() const noexcept { return ordered_; }
    operator std::span<const region_coord>() const { return ordered_ ? ordered_->contiguous() : flat_; }

  private:
    const resident_order* ordered_ = nullptr;
    std::span<const region_coord> flat_;
};

[[nodiscard]] inline std::optional<resident_order_view> order_of(const version& snapshot) {
    if (const auto* order = tile_part<resident_order>(snapshot, order_kind))
        return *order;
    if (const auto* order = tile_part<std::vector<region_coord>>(snapshot, order_kind))
        return std::span<const region_coord>(*order);
    return std::nullopt;
}

} // namespace khaoz::worlddata::tiles
