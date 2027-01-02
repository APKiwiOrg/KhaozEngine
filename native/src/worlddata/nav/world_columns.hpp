#pragma once

#include "block_reads.hpp"
#include "footprint.hpp"
#include "path_world.hpp"

namespace khaoz::worlddata::nav {

/// The columns of the loaded blocks for one body. It remembers the first missing block that an answer needed.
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
    world_columns(const path_world& world, uint32_t body, block_reads* reads = nullptr) noexcept
        : world_(&world), numbers_(&world.identity().bodies[body].numbers), body_(body), reads_(reads) {}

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
    /// Reads the columns of one row one after the other.
    class row {
      public:
        void begin(const world_columns& columns, int z) noexcept {
            columns_ = &columns;
            z_ = z;
            if (const auto in_block = static_cast<unsigned>(z - begin_z_); in_block < block_side) {
                if (read_)
                    row_ = read_->row_at(static_cast<int>(in_block));
            } else {
                begin_x_ = nowhere;
            }
        }
        [[nodiscard]] column at(int x) noexcept {
            if (static_cast<unsigned>(x - begin_x_) >= block_side)
                enter(x);
            return read_ ? column{read_, row_.column(static_cast<unsigned>(x - begin_x_))} : column{};
        }
        [[nodiscard]] bool needs_read() const noexcept { return !observed_; }
        void require(int x) noexcept;
        [[nodiscard]] bool closed() const noexcept;

      private:
        void enter(int x) noexcept;

        const world_columns* columns_{};
        const loaded_block* loaded_{};
        const surface_columns* read_{};
        bool observed_{};
        surface_columns::row row_;
        // Counted from the edge, where no block begins, so the first column enters its own.
        static constexpr int nowhere = std::numeric_limits<int>::max();
        int z_{}, begin_x_{nowhere}, begin_z_{nowhere};
    };
    /// The body in the block of a column of the path world, or nothing for a column that is empty or not loaded.
    [[nodiscard]] const block_body* body_at(int x, int z) const noexcept {
        return enter(block_of(x, z)) ? &block_->bodies[body_] : nullptr;
    }
    /// The loaded block that holds a column.
    [[nodiscard]] const loaded_block* loaded_at(int x, int z) const noexcept {
        return enter(block_of(x, z)) ? block_ : nullptr;
    }

    /// The loaded block at a place, without counting it as read. The one that was read last needs no look at the list.
    [[nodiscard]] const loaded_block* known(block_place place) const noexcept {
        return block_ && block_->place == place ? block_ : world_->find(place);
    }

    /// Whether a block was lacking or one too many, which a search asks after every operation.
    [[nodiscard]] bool waits() const noexcept { return stopped_; }
    [[nodiscard]] bool limited() const noexcept { return reads_ && reads_->limited(); }
    [[nodiscard]] bool require(const loaded_block* found, int x, int z) const noexcept {
        return found ? observe(*found) : absent(block_of(x, z));
    }
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return lacking_; }
    void ask_again() const noexcept {
        lacking_.reset();
        stopped_ = limited();
    }
    void miss(block_place place) const noexcept {
        if (!lacking_)
            lacking_ = place;
        stopped_ = true;
    }

  private:
    [[nodiscard]] bool enter(block_place place) const noexcept {
        return (block_ && block_->place == place) || find(place);
    }
    [[nodiscard]] bool find(block_place place) const noexcept;
    [[nodiscard]] bool observe(const loaded_block& loaded) const noexcept;
    [[nodiscard]] const surface_columns& surfaces(const loaded_block& loaded) const noexcept;
    [[nodiscard]] bool absent(block_place place) const noexcept;

    const path_world* world_{};
    const khaoz_nav_body* numbers_{};
    uint32_t body_{};
    block_reads* reads_{};
    // One question has these columns for itself, so what it saw last needs no guard.
    mutable const loaded_block* block_{};
    mutable const surface_columns* read_{};
    mutable std::optional<block_place> lacking_;
    mutable bool stopped_{};
};

extern template class footprint_request<world_columns>;

} // namespace khaoz::worlddata::nav
