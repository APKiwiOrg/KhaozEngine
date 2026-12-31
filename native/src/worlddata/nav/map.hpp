#pragma once

#include "khaoz/khaoz_nav.h"

#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::nav {

inline constexpr int page_side = 64;
inline constexpr int page_cells = page_side * page_side;
using cell_key = uint64_t;

struct node {
    int32_t layer, x, z;
    friend bool operator==(node, node) = default;
};

/// A position in the plane of the ground.
struct ground_point {
    float x, z;
    friend bool operator==(ground_point, ground_point) = default;
};

/// What a managed cast from float to int gives: it stops at the ends of the range, and NaN is zero.
[[nodiscard]] int32_t managed_int(float value) noexcept;

struct grid_axis {
    float origin, size;
};

struct direction {
    int32_t x, z;
};
inline constexpr std::array<direction, 8> directions{
    {{1, 0}, {-1, 0}, {0, 1}, {0, -1}, {1, 1}, {1, -1}, {-1, 1}, {-1, -1}}};

/// The number of the direction that leads by one cell or none along each axis, not by none along both.
[[nodiscard]] constexpr std::size_t direction_to(direction step) noexcept {
    constexpr std::array<uint8_t, 9> numbers{7, 3, 5, 1, 8, 0, 6, 2, 4};
    return numbers[static_cast<std::size_t>(step.z + 1) * 3 + static_cast<std::size_t>(step.x + 1)];
}

struct cell_state {
    uint16_t clearance{};
    bool accepted{};
    uint8_t exits{};
    float surface{std::numeric_limits<float>::quiet_NaN()};
    float resting{std::numeric_limits<float>::quiet_NaN()};

    [[nodiscard]] bool passable(float cell_size, float radius) const noexcept {
        return clearance != 0 && static_cast<float>(clearance) * cell_size * 0.5F >= radius;
    }
};

struct link_group {
    std::size_t offset;
    uint32_t first, count;
};

struct refusal_page;

struct page {
    std::array<cell_state, page_cells> cells;
    std::vector<khaoz_nav_link> links;
    std::vector<link_group> groups;
    std::size_t index{};
    mutable std::atomic<refusal_page*> exclusions{};

    [[nodiscard]] static constexpr std::size_t offset(int x, int z) noexcept {
        return static_cast<std::size_t>(z % page_side) * page_side + static_cast<std::size_t>(x % page_side);
    }
    [[nodiscard]] std::span<const khaoz_nav_link> links_at(std::size_t offset) const noexcept;
};

/// Where the cells of a grid lie.
struct cell_grid {
    khaoz_nav_layer grid{};

    [[nodiscard]] bool contains(int x, int z) const noexcept {
        return x >= 0 && x < grid.width && z >= 0 && z < grid.height;
    }
    [[nodiscard]] std::optional<direction> cell_of(float x, float z) const noexcept;
    [[nodiscard]] std::optional<direction> unbounded_cell_of(float x, float z) const noexcept;
    /// The cell as the managed grid names it, also for a point far outside or one that is not a number.
    [[nodiscard]] direction managed_cell_of(float x, float z) const noexcept;
    [[nodiscard]] ground_point to_local(ground_point world) const noexcept;
    [[nodiscard]] ground_point center(int x, int z) const noexcept;
};

struct layer : cell_grid {
    cell_key first_key{};
    bool has_surfaces{};
    bool plain{};
    /// An open cell of a grid with heights can hold NaN, which is not a missing height.
    bool keeps_nan_heights{};
    std::size_t page_width{};
    std::vector<std::unique_ptr<page>> pages;

    [[nodiscard]] cell_key key(int x, int z) const noexcept;
    [[nodiscard]] std::size_t page_index(int x, int z) const noexcept {
        return static_cast<std::size_t>(z / page_side) * page_width + static_cast<std::size_t>(x / page_side);
    }
    [[nodiscard]] const page* page_at(int x, int z) const noexcept {
        return contains(x, z) ? pages[page_index(x, z)].get() : nullptr;
    }
    [[nodiscard]] cell_state cell(int x, int z) const noexcept;
    [[nodiscard]] khaoz_nav_vector feet(int x, int z) const noexcept;
    [[nodiscard]] khaoz_nav_vector feet(int x, int z, const cell_state& state) const noexcept;
};

/// Where captured columns begin and end.
struct capture_extent {
    float min_x{}, min_z{}, max_x{}, max_z{}, cell_size{};
};

struct capture : capture_extent {
    int32_t width{}, height{};
    std::vector<uint32_t> starts;
    std::vector<khaoz_nav_surface> surfaces;

    [[nodiscard]] bool present() const noexcept { return !starts.empty(); }
    [[nodiscard]] std::span<const khaoz_nav_surface> column(int x, int z) const noexcept {
        if (x < 0 || z < 0 || x >= width || z >= height)
            return {};
        const auto i = static_cast<std::size_t>(z) * static_cast<std::size_t>(width) + static_cast<std::size_t>(x);
        return std::span(surfaces).subspan(starts[i], starts[i + 1] - starts[i]);
    }
};

class exclusion_cache;
class search_bound;
class search_topology;

/// Baked: with captured columns and the decisions of one body. Guarded: the decisions without the columns.
/// Plain: neither, so each question brings its own radius.
enum class map_kind : uint8_t { baked, guarded, plain };

struct map {
    map();
    ~map();

    map_kind kind{};
    khaoz_nav_body body{};
    capture columns;
    std::vector<layer> layers;
    std::size_t page_count{};
    uint32_t known_areas{};
    std::unique_ptr<exclusion_cache> exclusions;
    std::unique_ptr<search_bound> bound;
    std::unique_ptr<search_topology> topology;
    [[nodiscard]] const layer* layer_at(int32_t index) const noexcept {
        return index >= 0 && static_cast<std::size_t>(index) < layers.size() ? &layers[static_cast<std::size_t>(index)]
                                                                             : nullptr;
    }
    [[nodiscard]] cell_state cell(node at) const noexcept;
    [[nodiscard]] std::span<const khaoz_nav_link> links(node at) const noexcept;
    [[nodiscard]] std::size_t storage_bytes() const noexcept;
};

/* An exit bit covers its own sweep. The target's cell and a diagonal's companions are asked separately. */
struct refused_bits {
    bool cell{};
    uint8_t exits{};
};

struct page_exclusions {
    const refusal_page* first{};
    uint64_t mask{};

    [[nodiscard]] refused_bits at(std::size_t offset) const noexcept;
    [[nodiscard]] bool refuses_link(std::size_t link_index) const noexcept;
};

struct view {
    std::shared_ptr<const map> owner;
    uint32_t areas{};

    [[nodiscard]] page_exclusions refusals_at(const page& source) const noexcept;
    [[nodiscard]] refused_bits refused(const page& source, std::size_t offset) const noexcept;
    [[nodiscard]] bool refuses_link(const page& source, std::size_t link_index) const noexcept;
};

[[nodiscard]] khaoz_status make_map(const khaoz_nav_map_desc& input, std::shared_ptr<const map>& result);

} // namespace khaoz::worlddata::nav
