#pragma once

#include "ground_lattice.hpp"
#include "resource_transforms.hpp"

#include <cstddef>
#include <cstdint>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Where the floors of a map really stand. Each place has metres of its own, in which the lattices of its floors lie as
/// they say. A floor that nobody has moved stands in place 0.
class floor_places {
  public:
    struct moved_floor {
        std::string_view surface;
        effective_transform pose;
    };
    struct way {
        std::uint32_t from;
        std::uint32_t to;
    };

    floor_places() : poses_{{0, 0, 0, 0, 1}} {}
    /// The names outlive this.
    explicit floor_places(std::vector<moved_floor> moved);
    /// Makes room for more floors, and changes nothing when there is none.
    void reserve(std::size_t more);
    /// Takes in one more floor. The places so far keep their numbers. It cannot fail when there is room for it.
    void add(const moved_floor& floor);
    /// The most that this takes for a floor while its lists grow.
    static constexpr std::uint64_t floor_bytes =
        3 * (sizeof(moved_floor) + sizeof(effective_transform) + 2 * sizeof(std::uint64_t));

    /// The same for floors that stand alike. Their heights do not count.
    [[nodiscard]] std::uint32_t of(std::string_view surface) const noexcept;
    [[nodiscard]] std::uint32_t count() const noexcept { return static_cast<std::uint32_t>(poses_.size()); }
    [[nodiscard]] double scale(std::uint32_t place) const { return poses_[place].scale; }
    /// A point in the metres of another place. It is rounded, and never further off than the margin there.
    [[nodiscard]] exact_xz point(const exact_xz& at, way through) const;
    [[nodiscard]] exact_value margin(std::uint32_t place) const;
    /// How long a stretch of one place is in another one, rounded up.
    [[nodiscard]] exact_value length(const exact_value& stretch, way through) const;

  private:
    struct standing_floor {
        std::string_view surface;
        std::uint32_t place;
    };

    std::vector<effective_transform> poses_;
    /// The places in the order of their poses.
    std::vector<std::uint32_t> ordered_{0};
    /// In the ordinal order of their names.
    std::vector<standing_floor> moved_;
};

} // namespace khaoz::worlddata::map
