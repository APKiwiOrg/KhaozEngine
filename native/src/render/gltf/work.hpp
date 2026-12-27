#pragma once

#include "limits.hpp"

#include <cstdint>

namespace khaoz::render::gltf {

// What the checks have gone through. Tests judge the work by these counts, never by a clock.
class work_count {
  public:
    // Refuses, and counts nothing, once the elements of all checks would pass the budget.
    void visit(std::uint64_t elements, subject at) {
        require_within(limits::visited_elements, elements_ + elements, at);
        elements_ += elements;
    }
    [[nodiscard]] std::uint64_t elements() const noexcept { return elements_; }

  private:
    std::uint64_t elements_ = 0;
};

} // namespace khaoz::render::gltf
