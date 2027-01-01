#pragma once

#include "folder_budget.hpp"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::map {

/// What something shared takes: as long as it lives, and at the worst moment while it was read.
struct share_cost {
    std::uint64_t kept = 0;
    std::uint64_t reading = 0;
};

/// Something shared in the hands of one window. The budget of that window pays for the whole of it until this dies, as
/// if the window had read it alone, so a neighbour never decides whether a window opens. The budget outlives this.
template <typename Content> class held_piece {
  public:
    held_piece() noexcept = default;
    /// Throws budget_exceeded when the window has no room to read it by itself.
    held_piece(std::shared_ptr<const Content> content, const share_cost& cost, folder_budget& budget)
        : content_(std::move(content)), budget_(&budget) {
        const budget_room worst_moment(budget, cost.reading - std::min(cost.reading, cost.kept));
        if (!budget.charge(cost.kept))
            throw budget_exceeded{};
        cost_ = cost;
    }
    /// Admits an owned piece before making it and rolls back the charge if making it fails.
    template <typename Make>
    [[nodiscard]] static held_piece make_owned(std::uint64_t bytes, folder_budget& budget, const Make& make) {
        held_piece owned({}, {bytes, bytes}, budget);
        owned.content_ = make();
        return owned;
    }

    held_piece(const held_piece&) = delete;
    held_piece& operator=(const held_piece&) = delete;
    held_piece(held_piece&& other) noexcept
        : content_(std::move(other.content_)), budget_(std::exchange(other.budget_, nullptr)),
          cost_(std::exchange(other.cost_, {})) {}
    held_piece& operator=(held_piece&& other) noexcept {
        held_piece taken(std::move(other));
        std::swap(content_, taken.content_);
        std::swap(budget_, taken.budget_);
        std::swap(cost_, taken.cost_);
        return *this;
    }
    ~held_piece() {
        content_.reset();
        if (budget_ != nullptr)
            budget_->release(cost_.kept);
    }

    [[nodiscard]] explicit operator bool() const noexcept { return content_ != nullptr; }
    [[nodiscard]] const Content& operator*() const noexcept { return *content_; }
    [[nodiscard]] const Content* operator->() const noexcept { return content_.get(); }
    [[nodiscard]] const Content* get() const noexcept { return content_.get(); }
    [[nodiscard]] std::uint64_t kept() const noexcept { return cost_.kept; }
    [[nodiscard]] share_cost cost() const noexcept { return cost_; }

  private:
    std::shared_ptr<const Content> content_;
    folder_budget* budget_ = nullptr;
    share_cost cost_;
};

} // namespace khaoz::worlddata::map
