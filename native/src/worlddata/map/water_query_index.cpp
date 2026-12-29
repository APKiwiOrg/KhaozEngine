#include "water_query.hpp"

#include "paint_clip.hpp"
#include "water_query_bytes.hpp"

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

namespace charge = water_query_bytes;

struct fragment_counts {
    std::size_t parts = 0;
    std::size_t regions = 0;
    std::size_t contours = 0;
};

static_assert(!charge::release_container_layout || sizeof(fragment_counts) <= charge::fragment_counts);

std::string part_id(const water_occupied_part& part) {
    return occupied_fragment(
        {part.space, {}, {}, {}, part.lower.identity, part.upper.identity, part.path, part.parent, false});
}

std::size_t polygon_limbs(const water_polygon& polygon) {
    std::size_t count = 0;
    for (const auto& point : polygon)
        count += water_exact_storage::limb_count(point.x) + water_exact_storage::limb_count(point.z);
    return count;
}

} // namespace

const water_domain_shape* water_query_entry::shape() const noexcept {
    if (effective && effective->domain)
        return &*effective->domain;
    return domain ? &*domain : nullptr;
}

void water_query_entry::index_domain(scene_acquisition_admission::workspace& work) {
    if (const auto* domain_shape = shape(); domain_shape && domain_shape->pieces.size() > small_query) {
        work.reserve(charge::index);
        auto& index = pieces.emplace();
        index.reserve_candidates(domain_shape->pieces.size(), work);
        for (std::size_t i = 0; i < domain_shape->pieces.size(); ++i)
            index.add(i, &domain_shape->pieces[i].extent());
        index.seal(work);
    }
}

void water_query_entry::keep_fragments(const water_body_geometry& body, scene_acquisition_admission::workspace& work) {
    if (body.status != water_body_status::complete || !body.occupied)
        return;
    auto planning = work.subscope();
    planning.reserve(256);
    std::map<std::string, fragment_counts, ordinal_less> counts;
    const auto covered = [&](const water_occupied_part& part) {
        return std::ranges::find(authored->covers, part.space, &record_ref::id) != authored->covers.end();
    };
    for (const auto& part : body.occupied->parts) {
        if (!covered(part))
            continue;
        auto id = part_id(part);
        if (id.empty())
            continue;
        const auto where = counts.lower_bound(id);
        const bool new_id = where == counts.end() || where->first != id;
        if (new_id)
            planning.reserve(charge::map_links + charge::text + charge::fragment_counts + charge::digest_text);
        ++counts.try_emplace(where, id)->second.parts;
        limb_count += polygon_limbs(part.polygon);
    }
    for (const auto& source : body.regions.regions) {
        if (!source.fragment)
            continue;
        const auto at = counts.find(source.fragment->id);
        if (at == counts.end())
            continue;
        ++at->second.regions;
        for (const auto& shape : source.semantic)
            limb_count += polygon_limbs(shape);
    }
    for (const auto& source : body.regions.closed_contours) {
        if (!source.fragment)
            continue;
        const auto at = counts.find(*source.fragment);
        if (at == counts.end())
            continue;
        ++at->second.contours;
        limb_count += water_exact_storage::limb_count(source.from.x) + water_exact_storage::limb_count(source.from.z) +
                      water_exact_storage::limb_count(source.to.x) + water_exact_storage::limb_count(source.to.z);
    }

    if (limb_count != 0) {
        work.reserve(charge::limb * limb_count);
        limbs = std::make_unique_for_overwrite<std::uint64_t[]>(limb_count);
    }
    std::span remaining(limbs.get(), limb_count);
    const auto keep = [&](const wide_rational& value) {
        const auto count = water_exact_storage::limb_count(value);
        wide_rational result;
        if (value.copy_to(remaining.first(count), result) != exact_status::ok)
            throw paint::precision_error{};
        remaining = remaining.subspan(count);
        return result;
    };
    const auto polygon = [&](const water_polygon& input) {
        work.reserve(charge::wide_point * input.size());
        water_polygon copy;
        copy.reserve(input.size());
        for (const auto& vertex : input)
            copy.push_back({keep(vertex.x), keep(vertex.z)});
        return copy;
    };

    for (const auto& [id, count] : counts) {
        work.reserve(charge::map_links + charge::text + charge::fragment + charge::digest_text +
                     charge::polygon * count.parts + charge::region * count.regions + charge::contour * count.contours);
        auto& group = fragments.try_emplace(id).first->second;
        group.parts.reserve(count.parts);
        group.regions.reserve(count.regions);
        group.contours.reserve(count.contours);
    }
    for (const auto& part : body.occupied->parts) {
        if (!covered(part))
            continue;
        if (const auto at = fragments.find(part_id(part)); at != fragments.end())
            at->second.parts.push_back(polygon(part.polygon));
    }
    for (const auto& source : body.regions.regions) {
        if (!source.fragment)
            continue;
        const auto at = fragments.find(source.fragment->id);
        if (at == fragments.end())
            continue;
        auto& row = at->second.regions.emplace_back(region{source.kind, {}, {}});
        if (source.semantic.empty()) {
            work.reserve(charge::triangle * source.triangles.size());
            row.triangles.assign(source.triangles.begin(), source.triangles.end());
        } else {
            work.reserve(charge::polygon * source.semantic.size());
            row.semantic.reserve(source.semantic.size());
            for (const auto& shape : source.semantic)
                row.semantic.push_back(polygon(shape));
        }
    }
    for (const auto& source : body.regions.closed_contours) {
        if (!source.fragment)
            continue;
        if (const auto at = fragments.find(*source.fragment); at != fragments.end())
            at->second.contours.push_back(
                {{keep(source.from.x), keep(source.from.z)}, {keep(source.to.x), keep(source.to.z)}});
    }
}

void water_query_candidates::reserve_candidates(std::size_t count, scene_acquisition_admission::workspace& work) {
    static_assert(!charge::release_container_layout || sizeof(candidate) <= charge::candidate);
    work.reserve(charge::candidate * count);
    candidates_.reserve(count);
}

void water_query_candidates::add(std::size_t rank, const membership_rect* extent) {
    if (last_ == rank)
        return;
    last_ = rank;
    if (extent) {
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
    static_assert(!charge::release_container_layout || sizeof(node) <= charge::index_node);
    work.reserve(charge::rank * candidates_.size() + charge::index_node * nodes);
    order_.reserve(candidates_.size());
    tree_.reserve(nodes);
    for (std::size_t i = 0; i < candidates_.size(); ++i)
        order_.push_back(static_cast<std::uint32_t>(i));
    static_cast<void>(build(order_, true));
}

std::uint64_t water_query_candidates::inventory() const noexcept {
    return charge::candidate * candidates_.size() + charge::rank * order_.size() + charge::index_node * tree_.size();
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
    static_assert(!charge::release_container_layout || sizeof(cover) <= charge::cover);
    preparation.reserve(charge::cover * count);
    covers_.reserve(count);
    const auto missing = std::ranges::count_if(bodies_, [](const auto& body) {
        return body.effective && body.effective->status != water_body_status::complete && body.shape();
    });
    incomplete_.reserve_candidates(static_cast<std::size_t>(missing), preparation);
    for (std::size_t rank = 0; rank < bodies_.size(); ++rank) {
        auto& body = bodies_[rank];
        body.index_domain(preparation);
        for (const auto& entry : body.authored->covers)
            covers_.push_back({entry.id, rank});
        if (body.effective) {
            has_effective_ = true;
            if (body.effective->status != water_body_status::complete) {
                const auto* domain_shape = body.shape();
                incomplete_.add(rank, domain_shape ? &domain_shape->extent : nullptr);
            }
        }
    }
    std::ranges::sort(covers_, [](const cover& a, const cover& b) {
        const auto order = ordinal_compare(a.space, b.space);
        return order == 0 ? a.rank < b.rank : order < 0;
    });
    const auto duplicates = std::ranges::unique(
        covers_, [](const cover& a, const cover& b) { return a.space == b.space && a.rank == b.rank; });
    if (!duplicates.empty()) {
        auto compact_work = preparation.subscope();
        const auto unique = static_cast<std::size_t>(duplicates.begin() - covers_.begin());
        compact_work.reserve(charge::cover * unique);
        std::vector<cover>(covers_.begin(), duplicates.begin()).swap(covers_);
        preparation.release(charge::cover * count);
        compact_work.transfer_to(preparation, charge::cover * unique);
    }
    const auto for_each_index = [&](auto visit) {
        for (auto first = covers_.begin(); first != covers_.end();) {
            const auto last =
                std::ranges::upper_bound(first, covers_.end(), first->space, ordinal_less{}, &cover::space);
            if (last - first > static_cast<std::ptrdiff_t>(small_query))
                visit(first, last);
            first = last;
        }
    };
    std::size_t index_count = 0;
    for_each_index([&](auto, auto) { ++index_count; });
    preparation.reserve(charge::spatial_index * index_count);
    spatial_.reserve(index_count);
    for_each_index([&](auto first, auto last) {
        auto& index = spatial_.emplace_back(first->space, water_query_candidates{}).candidates;
        const auto known =
            std::ranges::count_if(first, last, [&](const auto& row) { return bodies_[row.rank].shape() != nullptr; });
        index.reserve_candidates(static_cast<std::size_t>(known), preparation);
        for (auto row = first; row != last; ++row) {
            const auto* domain_shape = bodies_[row->rank].shape();
            index.add(row->rank, domain_shape ? &domain_shape->extent : nullptr);
        }
        index.seal(preparation);
    });
    incomplete_.seal(preparation);
    preparation_ = preparation.publish(preparation.bytes());
}

} // namespace khaoz::worlddata::map
