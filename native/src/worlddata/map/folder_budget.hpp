#pragma once

#include <algorithm>
#include <cstdint>
#include <exception>
#include <limits>
#include <string>

namespace khaoz::worlddata::map {

/// Leaves work that has no file to name in its answer. Whoever knows the file turns it into one.
struct budget_exceeded final : std::exception {};

/// What a text in a std::deque takes beside its letters. The library of Windows gives each one a block of its own, and
/// the list of the blocks grows to twice its size beside the older half.
constexpr std::uint64_t listed_text = sizeof(std::string) + 3 * sizeof(void*);

/// The bytes that a caller lets a map take. They are charged before the memory is taken.
class folder_budget {
  public:
    explicit folder_budget(std::uint64_t limit = std::numeric_limits<std::uint64_t>::max()) noexcept : limit_(limit) {}
    folder_budget(const folder_budget&) = delete;
    folder_budget& operator=(const folder_budget&) = delete;
    ~folder_budget() {
        if (parent_ != nullptr)
            parent_->release(used_);
    }

    /// Tracks one operation's peak while charging each of its allocations to the window.
    [[nodiscard]] static folder_budget nested(folder_budget& parent) noexcept {
        return folder_budget(parent.left(), &parent);
    }

    [[nodiscard]] bool charge(std::uint64_t bytes) noexcept {
        if (bytes > left() || (parent_ != nullptr && !parent_->charge(bytes)))
            return false;
        used_ += bytes;
        peak_ = std::max(peak_, used_);
        return true;
    }
    void release(std::uint64_t bytes) noexcept {
        const auto released = std::min(bytes, used_);
        used_ -= released;
        if (parent_ != nullptr)
            parent_->release(released);
    }
    [[nodiscard]] std::uint64_t used() const noexcept { return used_; }
    [[nodiscard]] std::uint64_t left() const noexcept { return limit_ - used_; }
    /// The most that was charged at one time.
    [[nodiscard]] std::uint64_t peak() const noexcept { return peak_; }

  private:
    folder_budget(std::uint64_t limit, folder_budget* parent) noexcept : limit_(limit), parent_(parent) {}

    std::uint64_t limit_;
    folder_budget* parent_ = nullptr;
    std::uint64_t used_ = 0;
    std::uint64_t peak_ = 0;
};

/// Room that is charged as long as this lives. It throws budget_exceeded when there is not enough.
class budget_room {
  public:
    budget_room(folder_budget& budget, std::uint64_t bytes) : budget_(budget), bytes_(bytes) {
        if (!budget.charge(bytes))
            throw budget_exceeded{};
    }
    budget_room(const budget_room&) = delete;
    budget_room& operator=(const budget_room&) = delete;
    ~budget_room() { budget_.release(bytes_); }

  private:
    folder_budget& budget_;
    std::uint64_t bytes_;
};

/// Counts what a table takes while it grows, and gives it back when the table dies. It throws budget_exceeded.
class growing_room {
  public:
    explicit growing_room(folder_budget& budget) noexcept : budget_(budget) {}
    growing_room(const growing_room&) = delete;
    growing_room& operator=(const growing_room&) = delete;
    ~growing_room() { budget_.release(bytes_); }

    void charge(std::uint64_t bytes) {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
        bytes_ += bytes;
    }

  private:
    folder_budget& budget_;
    std::uint64_t bytes_ = 0;
};

/// Gives back what a piece of work has charged, apart from the bytes that it says stay.
class budget_scope {
  public:
    explicit budget_scope(folder_budget& budget) noexcept : budget_(budget), before_(budget.used()) {}
    budget_scope(const budget_scope&) = delete;
    budget_scope& operator=(const budget_scope&) = delete;
    ~budget_scope() { budget_.release(budget_.used() - std::min(budget_.used(), before_ + kept_)); }

    /// The work has charged at least this much.
    void keep(std::uint64_t bytes) noexcept { kept_ = bytes; }

  private:
    folder_budget& budget_;
    std::uint64_t before_;
    std::uint64_t kept_ = 0;
};

} // namespace khaoz::worlddata::map
