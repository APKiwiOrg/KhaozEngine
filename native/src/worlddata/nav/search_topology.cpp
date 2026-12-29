#include "search_topology.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

uint32_t page_cell(const page& page, std::size_t offset) noexcept {
    return static_cast<uint32_t>(page.index * page_cells + offset);
}

template <class Visit> void for_cells(const map& owner, Visit visit) {
    for (std::size_t layer_id = 0; layer_id < owner.layers.size(); ++layer_id) {
        const auto& grid = owner.layers[layer_id];
        for (int z = 0; z < grid.grid.height; ++z) {
            for (int start = 0; start < grid.grid.width;) {
                const auto* page = grid.pages[grid.page_index(start, z)].get();
                const int end = start + std::min(page_side, grid.grid.width - start);
                if (page) {
                    for (int x = start; x < end; ++x) {
                        const auto offset = page::offset(x, z);
                        if (const auto& cell = page->cells[offset]; cell.accepted)
                            visit(grid, *page, node{static_cast<int32_t>(layer_id), x, z}, offset, cell);
                    }
                }
                start = end;
            }
        }
    }
}

class unions {
  public:
    explicit unions(std::size_t count) : parents_(count), sizes(count) {}

    void add(uint32_t id) noexcept {
        parents_[id] = id;
        sizes[id] = 1;
    }

    uint32_t root(uint32_t id) noexcept {
        while (parents_[id] != id) {
            parents_[id] = parents_[parents_[id]];
            id = parents_[id];
        }
        return id;
    }

    void join(uint32_t first, uint32_t second) noexcept {
        first = root(first);
        second = root(second);
        if (first == second)
            return;
        if (sizes[first] < sizes[second])
            std::swap(first, second);
        parents_[second] = first;
        sizes[first] += sizes[second];
    }

    [[nodiscard]] uint32_t size(uint32_t root) const noexcept { return sizes[root]; }
    uint32_t& label(uint32_t root) noexcept { return parents_[root]; }

  private:
    std::vector<uint32_t> parents_, sizes;
};

double constrain(double scale, float cost, double span) noexcept {
    if (!std::isfinite(cost) || !std::isfinite(span))
        return 0.0;
    if (span == 0.0 || cost >= span)
        return scale;
    if (cost <= 0.0F)
        return 0.0;
    return std::min(scale, std::nextafter(cost / span, -std::numeric_limits<double>::infinity()));
}

node link_target(const khaoz_nav_link& link) noexcept { return {link.to_layer, link.to_x, link.to_z}; }

uint32_t target_id(const layer& grid, node cell) noexcept {
    return page_cell(*grid.page_at(cell.x, cell.z), page::offset(cell.x, cell.z));
}

} // namespace

bool search_topology::build(const map& owner) {
    if (owner.page_count > no_component / page_cells)
        return false;
    if (owner.layers.empty())
        return true;
    const auto& frame = owner.layers.front().grid;
    orthogonal_ = frame.cell_size;
    diagonal_ = orthogonal_ * 0x1.6a09e6p+0F;
    if (!std::isfinite(diagonal_))
        scale_ = 0.0;
    for (const auto& grid : owner.layers)
        shared_frame_ &= grid.grid.origin_x == frame.origin_x && grid.grid.origin_z == frame.origin_z &&
                         grid.grid.cell_size == frame.cell_size && grid.grid.yaw_radians == frame.yaw_radians &&
                         grid.grid.cell_yaw_cosine == frame.cell_yaw_cosine &&
                         grid.grid.cell_yaw_sine == frame.cell_yaw_sine;

    labels_.resize(owner.page_count);
    for (auto& page : labels_)
        page.fill(no_component);
    unions joined(owner.page_count * page_cells);
    for_cells(owner, [&](const layer&, const page& page, node, std::size_t offset, const cell_state&) {
        joined.add(page_cell(page, offset));
    });
    for_cells(owner, [&](const layer& grid, const page& page, node from, std::size_t offset, const cell_state& cell) {
        const uint32_t id = page_cell(page, offset);
        for (unsigned exits = cell.exits; exits != 0; exits &= exits - 1) {
            const auto [dx, dz] = directions[static_cast<std::size_t>(std::countr_zero(exits))];
            joined.join(id, target_id(grid, {from.layer, from.x + dx, from.z + dz}));
        }
        for (const auto& link : page.links_at(offset)) {
            const node to = link_target(link);
            joined.join(id, target_id(*owner.layer_at(to.layer), to));
            if (shared_frame_)
                scale_ = constrain(scale_, link.cost, distance(from, to));
        }
    });

    std::size_t small_members = 0;
    for (std::size_t page = 0; page < labels_.size(); ++page)
        for (std::size_t offset = 0; offset < page_cells; ++offset) {
            const auto id = static_cast<uint32_t>(page * page_cells + offset);
            if (joined.size(id) != 0)
                labels_[page][offset] = joined.root(id);
        }
    for (std::size_t page = 0; page < labels_.size(); ++page)
        for (std::size_t offset = 0; offset < page_cells; ++offset) {
            const auto id = static_cast<uint32_t>(page * page_cells + offset);
            if (labels_[page][offset] != id)
                continue;
            const uint32_t count = joined.size(id);
            joined.label(id) = static_cast<uint32_t>(components_.size());
            const uint32_t recorded = count <= certificate_node_limit ? count : 0;
            components_.push_back({small_members, recorded});
            small_members += recorded;
        }

    members_.resize(small_members);
    std::vector<uint32_t> written(components_.size());
    for_cells(owner, [&](const layer&, const page& page, node cell, std::size_t offset, const cell_state&) {
        auto& label = labels_[page.index][offset];
        label = joined.label(label);
        const auto [first, count] = components_[label];
        if (count != 0)
            members_[first + written[label]++] = cell;
    });
    return true;
}

double search_topology::distance(node from, node to) const noexcept {
    const int dx = std::abs(from.x - to.x);
    const int dz = std::abs(from.z - to.z);
    const int diagonals = std::min(dx, dz);
    double span = std::abs(dx - dz) * static_cast<double>(orthogonal_);
    if (diagonals != 0)
        span += diagonals * static_cast<double>(diagonal_);
    return span;
}

double search_topology::priority(node from, node to) const noexcept {
    return scale_ == 0.0 ? 0.0 : scale_ * distance(from, to);
}

uint32_t search_topology::component(const layer& grid, node cell) const noexcept {
    const auto* page = grid.page_at(cell.x, cell.z);
    return page ? labels_[page->index][page::offset(cell.x, cell.z)] : no_component;
}

std::span<const node> search_topology::members(uint32_t label) const noexcept {
    const auto [first, count] = components_[label];
    return std::span(members_).subspan(first, count);
}

std::size_t search_topology::storage_bytes() const noexcept {
    return sizeof(*this) + labels_.capacity() * sizeof(label_page) + components_.capacity() * sizeof(member_span) +
           members_.capacity() * sizeof(node);
}

} // namespace khaoz::worlddata::nav
