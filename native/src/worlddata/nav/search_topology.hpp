#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

inline constexpr uint32_t no_component = std::numeric_limits<uint32_t>::max();
inline constexpr uint32_t certificate_node_limit = 32'768;
inline constexpr uint32_t certificate_comparison_limit = 262'144;

class search_topology {
  public:
    [[nodiscard]] bool build(const map& owner);
    [[nodiscard]] bool shared_frame() const noexcept { return shared_frame_; }
    [[nodiscard]] double priority(node from, node to) const noexcept;
    [[nodiscard]] float walk_price(bool diagonal) const noexcept { return diagonal ? diagonal_ : orthogonal_; }
    [[nodiscard]] uint32_t component(const layer& grid, node cell) const noexcept;
    [[nodiscard]] std::span<const node> members(uint32_t label) const noexcept;
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    struct member_span {
        std::size_t first{};
        uint32_t count{};
    };
    using label_page = std::array<uint32_t, page_cells>;
    std::vector<label_page> labels_;
    std::vector<member_span> components_;
    std::vector<node> members_;
    float orthogonal_{}, diagonal_{};
    double scale_{1.0};
    bool shared_frame_{true};

    [[nodiscard]] double distance(node from, node to) const noexcept;
};

} // namespace khaoz::worlddata::nav
