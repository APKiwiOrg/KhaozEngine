#pragma once

#include "descent_facts.hpp"
#include "map.hpp"

namespace khaoz::worlddata::nav {

/// The record of one drop down a slope, as the rows that a caller gets.
class descent_record {
  public:
    /// What it reads must outlive this. The source is a column of the path world.
    descent_record(const descent_facts& facts, const descent_names& names, const descent_way& way, direction source);

    /// Says everything that takes no room of the caller, and how much room the rest takes.
    void describe(khaoz_nav_descent_rows& rows) const noexcept;
    [[nodiscard]] bool fits(const khaoz_nav_descent_rows& rows) const noexcept;
    void write(const khaoz_nav_descent_rows& rows) const noexcept;

  private:
    [[nodiscard]] uint32_t number_of(uint16_t owner) const noexcept;
    [[nodiscard]] khaoz_nav_descent_face row_of(const face_use& use) const noexcept;

    const descent_facts& facts_;
    const descent_names& names_;
    const descent_way& way_;
    direction source_;
    std::vector<uint16_t> owners_; ///< Of its faces, each once and in the order of the names.
    uint32_t points_{}, name_bytes_{};
};

} // namespace khaoz::worlddata::nav
