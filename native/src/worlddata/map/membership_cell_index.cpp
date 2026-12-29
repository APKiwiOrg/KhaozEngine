#include "membership_cell_index.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_cells.hpp"
#include "space_geometry.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool membership_cell_index::build(std::span<const membership_cell_product> cells, std::size_t& bytes,
                                  membership_byte_refusal* refusal) {
    static_assert(sizeof(root) <= membership_byte_sizes::cell_index_root);
    static_assert(sizeof(node) <= membership_byte_sizes::cell_index_node);
    const auto count = static_cast<std::size_t>(
        std::ranges::count_if(cells, [](const auto& cell) { return cell.surface->pose.has_value(); }));
    if (count == 0)
        return true;
    auto transient = bytes;
    if (!reserve_membership_bytes(count,
                                  membership_byte_sizes::rank + membership_byte_sizes::cell_index_root +
                                      2 * membership_byte_sizes::cell_index_node,
                                  transient, refusal))
        return false;
    std::vector<std::size_t> ranks;
    ranks.reserve(count);
    for (std::size_t i = 0; i < cells.size(); ++i)
        if (cells[i].surface->pose)
            ranks.push_back(i);
    std::ranges::sort(ranks, {}, [&](auto rank) { return cells[rank].surface->ground.id; });
    const auto surface_end = [&](auto start) {
        const auto id = cells[*start].surface->ground.id;
        return std::ranges::upper_bound(start, ranks.end(), id, {},
                                        [&](auto rank) { return cells[rank].surface->ground.id; });
    };
    std::size_t surfaces = 0;
    for (auto start = ranks.begin(); start != ranks.end(); start = surface_end(start))
        ++surfaces;
    nodes_.reserve(2 * count - surfaces);
    roots_.reserve(surfaces);
    for (auto start = ranks.begin(); start != ranks.end();) {
        const auto end = surface_end(start);
        const auto id = cells[*start].surface->ground.id;
        roots_.push_back({id, add(cells, {start, end})});
        start = end;
    }
    bytes -=
        nodes_.size() * membership_byte_sizes::cell_index_node + roots_.size() * membership_byte_sizes::cell_index_root;
    return true;
}

std::size_t membership_cell_index::add(std::span<const membership_cell_product> cells, std::span<std::size_t> ranks) {
    auto bounds = polygon_extent(cells[ranks.front()].polygon);
    auto rank = ranks.front();
    for (const auto current : ranks.subspan(1)) {
        const auto box = polygon_extent(cells[current].polygon);
        bounds.minimum.x = std::min(bounds.minimum.x, box.minimum.x);
        bounds.minimum.z = std::min(bounds.minimum.z, box.minimum.z);
        bounds.maximum.x = std::max(bounds.maximum.x, box.maximum.x);
        bounds.maximum.z = std::max(bounds.maximum.z, box.maximum.z);
        rank = std::min(rank, current);
    }
    const auto index = nodes_.size();
    nodes_.push_back({bounds, rank, no_membership_cell, no_membership_cell});
    if (ranks.size() > 1) {
        const auto middle = ranks.size() / 2;
        exact_value width, depth;
        const bool by_x = bounds.maximum.x.subtract(bounds.minimum.x, width) == exact_status::ok &&
                          bounds.maximum.z.subtract(bounds.minimum.z, depth) == exact_status::ok && width >= depth;
        std::ranges::nth_element(ranks, ranks.begin() + static_cast<std::ptrdiff_t>(middle), {}, [&](auto cell) {
            const auto box = polygon_extent(cells[cell].polygon);
            return std::pair{by_x ? box.minimum.x : box.minimum.z, cell};
        });
        nodes_[index].left = add(cells, ranks.first(middle));
        nodes_[index].right = add(cells, ranks.subspan(middle));
    }
    return index;
}

void membership_cell_index::visit(const fp::FpScope& scope, std::span<const membership_cell_product> cells,
                                  std::size_t index, exact_xz point, std::size_t& selected) const noexcept {
    const auto& row = nodes_[index];
    if (row.rank >= selected || !row.bounds.contains(point))
        return;
    if (row.left == no_membership_cell) {
        if (cells[row.rank].contains(scope, point))
            selected = row.rank;
        return;
    }
    visit(scope, cells, row.left, point, selected);
    visit(scope, cells, row.right, point, selected);
}

std::size_t membership_cell_index::find(const fp::FpScope& scope, const effective_surface& surface,
                                        std::span<const membership_cell_product> cells, exact_xz point) const noexcept {
    const auto match = std::ranges::lower_bound(roots_, surface.ground.id, {}, &root::surface);
    std::size_t selected = no_membership_cell;
    if (match != roots_.end() && match->surface == surface.ground.id)
        visit(scope, cells, match->index, point, selected);
    return selected;
}

} // namespace khaoz::worlddata::map
