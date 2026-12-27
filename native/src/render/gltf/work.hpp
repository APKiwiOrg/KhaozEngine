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
    // Members of JSON objects compared with each other, which the file size alone bounds.
    void compare(std::uint64_t members) noexcept { members_ += members; }
    [[nodiscard]] std::uint64_t members() const noexcept { return members_; }

  private:
    std::uint64_t elements_ = 0;
    std::uint64_t members_ = 0;
};

} // namespace khaoz::render::gltf
