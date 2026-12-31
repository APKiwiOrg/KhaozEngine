#pragma once

#include "path_world.hpp"

namespace khaoz::worlddata::nav {

struct area_part {
    block_place place;
    uint8_t label;
    friend bool operator==(area_part, area_part) = default;
};

struct world_view;

/// An upper bound on what the start can reach, followed in the direction of its exits.
class world_area {
  public:
    struct ends {
        area_part start, goal;
    };

    void begin(const world_view& view, ends places) noexcept;
    void take_list(const path_world& world) noexcept;
    void release() noexcept {
        body_ = nullptr;
        world_ = nullptr;
    }
    [[nodiscard]] uint32_t cells() const noexcept { return cells_; }
    [[nodiscard]] std::span<const area_part> parts() const noexcept { return {parts_.data(), count_}; }
    [[nodiscard]] bool contains(area_part part) const noexcept;
    [[nodiscard]] std::optional<node> next(uint64_t most, uint64_t& columns) noexcept;
    [[nodiscard]] bool over() const noexcept { return body_ == nullptr; }

  private:
    void enter(std::size_t part) noexcept;

    const path_world* world_{};
    const block_body* body_{};
    std::array<area_part, 64> parts_;
    std::size_t count_{}, current_{}, column_{};
    uint32_t index_{}, cells_{}, surface_{}, end_{};
    uint8_t rank_{};
};

} // namespace khaoz::worlddata::nav
