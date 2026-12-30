#pragma once

#include "footprint.hpp"
#include "path_world.hpp"

namespace khaoz::worlddata::nav {

/// The columns of the loaded blocks for one body, with what a footprint asks of map_columns. It remembers the first
/// block that an answer needed and did not find loaded.
class world_columns {
  public:
    struct column {
        const surface_columns* rows{};
        surface_span span{};

        [[nodiscard]] std::size_t size() const noexcept { return span.count; }
        [[nodiscard]] float height(std::size_t i) const noexcept { return rows->height(number(i)); }
        [[nodiscard]] khaoz_nav_surface surface(std::size_t i) const noexcept { return rows->surface(number(i)); }

      private:
        [[nodiscard]] uint32_t number(std::size_t i) const noexcept { return span.first + static_cast<uint32_t>(i); }
    };

    world_columns() = default;
    world_columns(const path_world& world, uint32_t body) noexcept
        : world_(&world), numbers_(&world.identity().bodies[body].numbers), body_(body) {}

    [[nodiscard]] static constexpr bool present() noexcept { return true; }
    [[nodiscard]] const khaoz_nav_body& body() const noexcept { return *numbers_; }
    [[nodiscard]] const capture_extent& extent() const noexcept { return world_->extent(); }
    [[nodiscard]] direction size() const noexcept { return world_->size(); }
    /// A column as the footprint reads it, counted from the edge.
    [[nodiscard]] column at(int x, int z) const noexcept {
        const auto [first_x, first_z] = world_->first_column();
        x += first_x;
        z += first_z;
        if (!enter(block_of(x, z)))
            return {};
        return {read_, read_->column(in_block_of(x), in_block_of(z))};
    }
    /// The body in the block of a column of the path world, or nothing for a column that is empty or not loaded.
    [[nodiscard]] const block_body* body_at(int x, int z) const noexcept {
        return enter(block_of(x, z)) ? &block_->bodies[body_] : nullptr;
    }
    /// The loaded block that holds a column.
    [[nodiscard]] const loaded_block* loaded_at(int x, int z) const noexcept {
        return enter(block_of(x, z)) ? block_ : nullptr;
    }

    [[nodiscard]] bool waits() const noexcept { return lacking_.has_value(); }
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return lacking_; }
    void ask_again() const noexcept { lacking_.reset(); }
    void miss(block_place place) const noexcept {
        if (!lacking_)
            lacking_ = place;
    }

  private:
    [[nodiscard]] bool enter(block_place place) const noexcept {
        return (block_ && block_->place == place) || find(place);
    }
    [[nodiscard]] bool find(block_place place) const noexcept;

    const path_world* world_{};
    const khaoz_nav_body* numbers_{};
    uint32_t body_{};
    // One question has these columns for itself, so what it saw last needs no guard.
    mutable const loaded_block* block_{};
    mutable const surface_columns* read_{};
    mutable std::optional<block_place> lacking_;
};

extern template class footprint_request<world_columns>;

} // namespace khaoz::worlddata::nav
