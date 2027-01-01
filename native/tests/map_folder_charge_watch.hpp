#pragma once

#include "counted_allocations.hpp"

#include "worlddata/map/folder_budget.hpp"

#include <algorithm>
#include <cstddef>

namespace khaoz::worlddata::map::test_folder {

/// Compares what is taken with what is charged at every allocation, so that a large charge at one time hides no missing
/// one at another.
class charge_watch {
  public:
    explicit charge_watch(const folder_budget& budget)
        : budget_(budget), before_(test::live_bytes() - static_cast<std::ptrdiff_t>(budget.used())) {
        test::after_each_allocation(look, this);
    }
    charge_watch(const charge_watch&) = delete;
    charge_watch& operator=(const charge_watch&) = delete;
    ~charge_watch() { test::after_each_allocation(nullptr, nullptr); }

    /// The most that was taken and not charged.
    [[nodiscard]] std::ptrdiff_t uncharged() const noexcept { return uncharged_; }

  private:
    static void look(void* self) {
        auto& watch = *static_cast<charge_watch*>(self);
        watch.uncharged_ = std::max(watch.uncharged_, test::live_bytes() - watch.before_ -
                                                          static_cast<std::ptrdiff_t>(watch.budget_.used()));
    }

    const folder_budget& budget_;
    std::ptrdiff_t before_;
    std::ptrdiff_t uncharged_ = 0;
};

} // namespace khaoz::worlddata::map::test_folder
