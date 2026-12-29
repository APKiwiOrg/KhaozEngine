#include "water_query.hpp"

#include <algorithm>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t small_query = 8;

constexpr auto no_child = std::numeric_limits<std::uint32_t>::max();

std::size_t node_count(std::size_t count) noexcept {
    if (count <= small_query)
        return 1;
    return 1U + node_count(count / 2U) + node_count(count - count / 2U);
}

template <typename Value> void reserve_row(std::vector<Value>& rows, scene_acquisition_admission::workspace& work) {
    const auto old = rows.capacity();
    if (rows.size() < old)
        return;
    const auto next = old + std::max<std::size_t>(1, old / 2);
    work.reserve(sizeof(Value) * next);
    rows.reserve(next);
    work.release(sizeof(Value) * old);
}

} // namespace

const water_domain_shape* water_query_entry::shape() const noexcept {
    if (effective && effective->domain)
        return &*effective->domain;
    return domain ? &*domain : nullptr;
}

void water_query_entry::index_domain(scene_acquisition_admission::workspace& work) {
    if (const auto* domain_shape = shape(); domain_shape && domain_shape->pieces.size() > small_query) {
        work.reserve(sizeof(water_query_candidates));
        auto& index = pieces.emplace();
        for (std::size_t i = 0; i < domain_shape->pieces.size(); ++i)
            index.add(i, &domain_shape->pieces[i].extent(), work);
        index.seal(work);
    }
}

void water_query_entry::keep_fragments(const water_body_geometry& body, scene_acquisition_admission::workspace& work) {
    if (body.status != water_body_status::complete || !body.occupied)
        return;
    work.reserve(sizeof(water_exact_storage));
    exact = std::make_unique<water_exact_storage>(*limbs);
    const auto polygon = [&](const water_polygon& input) {
        work.reserve(sizeof(wide_xz) * input.size());
        water_polygon copy;
        copy.reserve(input.size());
        for (const auto& vertex : input)
            copy.push_back(exact->keep(vertex));
        return copy;
    };
    auto digest_work = work.subscope();
    digest_work.reserve(256);
    for (const auto& part : body.occupied->parts) {
        const auto covers = authored->covers;
        if (std::ranges::find(covers, part.space, &record_ref::id) == covers.end())
            continue;
        auto id = occupied_fragment(
            {part.space, {}, {}, {}, part.lower.identity, part.upper.identity, part.path, part.parent, false});
        if (id.empty())
            continue;
        const auto at = fragments.lower_bound(id);
        if (at == fragments.end() || at->first != id)
            work.reserve(64U + sizeof(fragment) + id.size());
        auto& rows = fragments.try_emplace(at, std::move(id))->second.parts;
        reserve_row(rows, work);
        rows.push_back(polygon(part.polygon));
    }
    for (const auto& source : body.regions.regions) {
        if (!source.fragment)
            continue;
        const auto at = fragments.find(source.fragment->id);
        if (at == fragments.end())
            continue;
        auto& rows = at->second.regions;
        reserve_row(rows, work);
        auto& row = rows.emplace_back(region{source.kind, {}, {}});
        if (source.semantic.empty()) {
            work.reserve(sizeof(surface_triangle) * source.triangles.size());
            row.triangles.assign(source.triangles.begin(), source.triangles.end());
        } else {
            work.reserve(sizeof(water_polygon) * source.semantic.size());
            row.semantic.reserve(source.semantic.size());
            for (const auto& shape : source.semantic)
                row.semantic.push_back(polygon(shape));
        }
    }
    for (const auto& source : body.regions.closed_contours) {
        if (!source.fragment)
            continue;
        const auto at = fragments.find(*source.fragment);
        if (at == fragments.end())
            continue;
        auto& rows = at->second.contours;
        reserve_row(rows, work);
        rows.push_back({exact->keep(source.from), exact->keep(source.to)});
    }
}

void water_query_candidates::add(std::size_t rank, const membership_rect* extent,
                                 scene_acquisition_admission::workspace& work) {
    if (last_ == rank)
        return;
    last_ = rank;
    if (extent) {
        reserve_row(candidates_, work);
        candidates_.push_back({rank, extent});
    } else if (!first_unknown_) {
        first_unknown_ = rank;
    }
}

std::uint32_t water_query_candidates::build(std::span<std::uint32_t> order, bool split_x) {
    auto extent = *candidates_[order.front()].extent;
    for (const auto rank : order.subspan(1)) {
        const auto& next = *candidates_[rank].extent;
        extent.minimum = {std::min(extent.minimum.x, next.minimum.x), std::min(extent.minimum.z, next.minimum.z)};
        extent.maximum = {std::max(extent.maximum.x, next.maximum.x), std::max(extent.maximum.z, next.maximum.z)};
    }
    const auto id = static_cast<std::uint32_t>(tree_.size());
    tree_.push_back({extent, static_cast<std::uint32_t>(order.data() - order_.data()),
                     static_cast<std::uint32_t>(order.size()), no_child, no_child});
    if (order.size() > small_query) {
        std::ranges::sort(order, [&](std::uint32_t a, std::uint32_t b) {
            const auto& first = candidates_[a].extent->minimum;
            const auto& second = candidates_[b].extent->minimum;
            const auto defined = split_x ? first.x <=> second.x : first.z <=> second.z;
            return defined == 0 ? a < b : defined < 0;
        });
        const auto middle = order.size() / 2U;
        const auto left = build(order.first(middle), !split_x);
        const auto right = build(order.subspan(middle), !split_x);
        tree_[id].left = left;
        tree_[id].right = right;
    }
    return id;
}

void water_query_candidates::seal(scene_acquisition_admission::workspace& work) {
    if (candidates_.size() <= small_query)
        return;
    const auto nodes = node_count(candidates_.size());
    work.reserve(sizeof(std::uint32_t) * candidates_.size() + sizeof(node) * nodes);
    order_.reserve(candidates_.size());
    tree_.reserve(nodes);
    for (std::size_t i = 0; i < candidates_.size(); ++i)
        order_.push_back(static_cast<std::uint32_t>(i));
    static_cast<void>(build(order_, true));
}

std::uint64_t water_query_candidates::inventory() const noexcept {
    return sizeof(candidate) * candidates_.capacity() + sizeof(std::uint32_t) * order_.capacity() +
           sizeof(node) * tree_.capacity();
}

std::vector<std::size_t> water_query_candidates::containing(exact_xz point) const {
    std::vector<std::size_t> known;
    const auto append = [&](const candidate& row) {
        if (row.extent->contains(point))
            known.push_back(row.rank);
    };
    if (tree_.empty()) {
        for (const auto& row : candidates_)
            append(row);
    } else {
        std::vector<std::uint32_t> pending{0};
        while (!pending.empty()) {
            const auto& row = tree_[pending.back()];
            pending.pop_back();
            if (!row.extent.contains(point))
                continue;
            if (row.left != no_child) {
                pending.push_back(row.left);
                pending.push_back(row.right);
            } else {
                for (const auto rank : std::span(order_).subspan(row.begin, row.count))
                    append(candidates_[rank]);
            }
        }
        std::ranges::sort(known);
    }
    if (const auto& unknown = first_unknown_; unknown) {
        const auto after = std::ranges::lower_bound(known, *unknown);
        known.erase(after, known.end());
        known.push_back(*unknown);
    }
    return known;
}

water_query::water_query(const membership_cold_view& view, std::vector<water_query_entry> entries, std::string digest,
                         scene_acquisition_admission::workspace& preparation)
    : view_(view), bodies_(std::move(entries)), digest_(std::move(digest)) {
    std::size_t count = 0;
    for (const auto& body : bodies_)
        count += body.authored->covers.size();
    preparation.reserve(sizeof(cover) * count);
    covers_.reserve(count);
    for (std::size_t rank = 0; rank < bodies_.size(); ++rank) {
        auto& body = bodies_[rank];
        body.index_domain(preparation);
        for (const auto& entry : body.authored->covers)
            covers_.push_back({entry.id, rank});
        if (body.effective) {
            has_effective_ = true;
            if (body.effective->status != water_body_status::complete) {
                const auto* domain_shape = body.shape();
                incomplete_.add(rank, domain_shape ? &domain_shape->extent : nullptr, preparation);
            }
        }
    }
    std::ranges::sort(covers_, [](const cover& a, const cover& b) {
        const auto order = ordinal_compare(a.space, b.space);
        return order == 0 ? a.rank < b.rank : order < 0;
    });
    const auto duplicates = std::ranges::unique(
        covers_, [](const cover& a, const cover& b) { return a.space == b.space && a.rank == b.rank; });
    covers_.erase(duplicates.begin(), duplicates.end());
    for (auto first = covers_.begin(); first != covers_.end();) {
        const auto last = std::ranges::upper_bound(first, covers_.end(), first->space, ordinal_less{}, &cover::space);
        if (last - first > static_cast<std::ptrdiff_t>(small_query)) {
            preparation.reserve(64U + sizeof(water_query_candidates));
            auto& index = spatial_.try_emplace(first->space).first->second;
            for (auto row = first; row != last; ++row) {
                const auto* domain_shape = bodies_[row->rank].shape();
                index.add(row->rank, domain_shape ? &domain_shape->extent : nullptr, preparation);
            }
            index.seal(preparation);
        }
        first = last;
    }
    incomplete_.seal(preparation);
    preparation_ = preparation.publish(preparation.bytes());
}

} // namespace khaoz::worlddata::map
