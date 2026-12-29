#pragma once

#include "water_resource_cell.hpp"

#include <set>

namespace khaoz::worlddata::map {

class water_cell_storage {
  public:
    static constexpr std::uint64_t cell_bytes = 256;
    static constexpr std::uint64_t region_bytes = 64;
    static constexpr std::uint64_t triangle_bytes = 144;

    [[nodiscard]] std::string_view text(std::string_view value, scene_acquisition_admission::workspace& work);
    [[nodiscard]] const water_cell_fragment* fragment(const water_region_fragment& value,
                                                      scene_acquisition_admission::workspace& work);
    void seal(std::span<water_resource_cell> cells, scene_acquisition_admission::workspace& work);
    [[nodiscard]] std::uint64_t inventory() const noexcept;

  private:
    struct boundary_less {
        bool operator()(const water_cell_boundary& left, const water_cell_boundary& right) const noexcept;
    };
    struct fragment_less {
        using is_transparent = void;
        bool operator()(const water_cell_fragment& left, const water_cell_fragment& right) const noexcept;
        bool operator()(const water_cell_fragment& left, std::string_view right) const noexcept;
        bool operator()(std::string_view left, const water_cell_fragment& right) const noexcept;
    };

    [[nodiscard]] const water_cell_boundary* boundary(const membership_boundary_identity& value,
                                                      scene_acquisition_admission::workspace& work);

    std::vector<char> text_pool_;
    std::vector<water_cell_boundary> retained_boundaries_;
    std::vector<water_cell_fragment> retained_fragments_;
    struct draft {
        std::set<std::string, ordinal_less> texts;
        std::set<water_cell_boundary, boundary_less> boundaries;
        std::set<water_cell_fragment, fragment_less> fragments;
    };
    std::unique_ptr<draft> draft_ = std::make_unique<draft>();
};

[[nodiscard]] std::uint64_t water_cell_inventory(const water_resource_cell& cell) noexcept;

} // namespace khaoz::worlddata::map
