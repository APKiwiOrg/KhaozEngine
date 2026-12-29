#include "scene_foliage_index.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>
#include <set>

namespace khaoz::worlddata::map {
namespace {

constexpr double bucket_unit = 32.0;
constexpr double bucket_growth = 8.0;
constexpr double buckets_per_row = 64.0;

std::int64_t bucket_at(double metres, double size) noexcept {
    const auto cell = std::floor(metres / size);
    if (std::isnan(cell))
        return 0;
    constexpr double end = 0x1p63;
    if (cell >= end)
        return std::numeric_limits<std::int64_t>::max();
    if (cell <= -end)
        return std::numeric_limits<std::int64_t>::min();
    return static_cast<std::int64_t>(cell);
}

double first_meeting(foliage_bounds query, foliage_bounds row) noexcept {
    std::uint64_t low = 0;
    auto high = std::bit_cast<std::uint64_t>(std::numeric_limits<double>::max());
    while (low < high) {
        const auto centre = low + (high - low) / 2;
        if (query.padded(std::bit_cast<double>(centre)).meets(row))
            high = centre;
        else
            low = centre + 1;
    }
    return std::bit_cast<double>(low);
}

} // namespace

double scene_foliage_index::bucket_span::cells() const noexcept {
    return (static_cast<double>(max_x) - static_cast<double>(min_x) + 1.0) *
           (static_cast<double>(max_z) - static_cast<double>(min_z) + 1.0);
}

scene_foliage_index::bucket_span scene_foliage_index::bucket_range(foliage_bounds bounds, double size) noexcept {
    return {bucket_at(bounds.min_x, size), bucket_at(bounds.min_z, size), bucket_at(bounds.max_x, size),
            bucket_at(bounds.max_z, size)};
}

template <typename Visit>
void scene_foliage_index::visit_buckets(const level& current_level, bucket_span range, Visit&& visit) {
    for (auto z = current_level.by_z.lower_bound(range.min_z); z != current_level.by_z.end() && z->first <= range.max_z;
         ++z) {
        const auto& axis = z->second;
        for (auto x = axis.lower_bound(range.min_x); x != axis.end() && x->first <= range.max_x; ++x)
            visit(x->second);
    }
}

bool foliage_bounds::meets(foliage_bounds other) const noexcept {
    return min_x <= other.max_x && max_x >= other.min_x && min_z <= other.max_z && max_z >= other.min_z;
}

foliage_bounds foliage_bounds::united(foliage_bounds other) const noexcept {
    return {std::min(min_x, other.min_x), std::min(min_z, other.min_z), std::max(max_x, other.max_x),
            std::max(max_z, other.max_z)};
}

foliage_bounds foliage_bounds::padded(double distance) const noexcept {
    return {min_x - distance, min_z - distance, max_x + distance, max_z + distance};
}

foliage_bounds foliage_bounds::envelope() const noexcept {
    return padded(1e-3 + 1e-9 * std::max({std::abs(min_x), std::abs(min_z), std::abs(max_x), std::abs(max_z)}));
}

foliage_bounds foliage_envelope(const fp::FpScope& scope, membership_rect rectangle) noexcept {
    return foliage_bounds{rectangle.minimum.x.to_double(scope), rectangle.minimum.z.to_double(scope),
                          rectangle.maximum.x.to_double(scope), rectangle.maximum.z.to_double(scope)}
        .envelope();
}

void scene_foliage_index::build(std::span<const foliage_bounds> bounds) {
    bounds_.assign(bounds.begin(), bounds.end());
    levels_.clear();
    for (std::size_t row = 0; row < bounds_.size(); ++row) {
        double size = bucket_unit;
        auto range = bucket_range(bounds_[row], size);
        std::size_t rank = 0;
        while (range.cells() > buckets_per_row) {
            ++rank;
            size *= bucket_growth;
            range = bucket_range(bounds_[row], size);
        }
        if (rank >= levels_.size())
            levels_.resize(rank + 1);
        auto& current_level = levels_[rank];
        for (auto z = range.min_z;; ++z) {
            auto& axis = current_level.by_z[z];
            for (auto x = range.min_x;; ++x) {
                const auto [item, fresh] = axis.try_emplace(x);
                if (fresh)
                    item->second.order = current_level.used++;
                item->second.rows.push_back(row);
                if (x == range.max_x)
                    break;
            }
            if (z == range.max_z)
                break;
        }
    }
}

foliage_hits scene_foliage_index::query(foliage_bounds bounds, const foliage_query_progress* progress) const {
    foliage_hits hits;
    std::set<std::size_t> seen;
    const auto inspect = [&](const bucket& item) {
        for (const auto row : item.rows) {
            if (progress != nullptr) {
                progress->visit(progress->state, 1);
                if (progress->emitted[row] == progress->epoch)
                    continue;
            }
            if (seen.insert(row).second && bounds_[row].meets(bounds)) {
                if (progress != nullptr)
                    progress->emitted[row] = progress->epoch;
                hits.rows.push_back(row);
            }
        }
    };
    double size = bucket_unit;
    for (const auto& current_level : levels_) {
        const auto range = bucket_range(bounds, size);
        size *= bucket_growth;
        const bool sparse = range.cells() > static_cast<double>(current_level.used);
        if (progress != nullptr)
            progress->visit(progress->state, sparse ? current_level.used : static_cast<std::size_t>(range.cells()));
        std::vector<const bucket*> buckets;
        visit_buckets(current_level, range, [&](const bucket& item) {
            if (sparse)
                buckets.push_back(&item);
            else
                inspect(item);
        });
        // Sparse queries follow the managed dictionary's insertion order.
        std::ranges::sort(buckets, {}, &bucket::order);
        for (const auto* item : buckets)
            inspect(*item);
    }
    hits.candidates = seen.size();
    return hits;
}

scene_foliage_index::growing_query::growing_query(const scene_foliage_index& index, foliage_bounds bounds)
    : index_(index), bounds_(bounds), ranges_(index.levels_.size()) {}

void scene_foliage_index::growing_query::inspect(std::size_t row, foliage_bounds window,
                                                 std::vector<std::size_t>& hits) {
    if (!seen_.insert(row).second)
        return;
    const auto bounds = index_.bounds_[row];
    if (bounds.meets(window))
        hits.push_back(row);
    else
        later_.emplace(first_meeting(bounds_, bounds), row);
}

std::vector<std::size_t> scene_foliage_index::growing_query::expand(double padding) {
    const auto window = bounds_.padded(padding);
    std::vector<std::size_t> hits;
    while (!later_.empty() && later_.top().first <= padding) {
        hits.push_back(later_.top().second);
        later_.pop();
    }
    double size = bucket_unit;
    for (std::size_t rank = 0; rank < ranges_.size(); ++rank) {
        const auto current = bucket_range(window, size);
        size *= bucket_growth;
        auto& previous = ranges_[rank];
        const auto admit = [&](bucket_span strip) {
            visit_buckets(index_.levels_[rank], strip, [&](const bucket& item) {
                for (const auto row : item.rows)
                    inspect(row, window, hits);
            });
        };
        if (previous) {
            const auto old = *previous;
            if (current.min_z < old.min_z)
                admit({current.min_x, current.min_z, current.max_x, old.min_z - 1});
            if (current.max_z > old.max_z)
                admit({current.min_x, old.max_z + 1, current.max_x, current.max_z});
            if (current.min_x < old.min_x)
                admit({current.min_x, old.min_z, old.min_x - 1, old.max_z});
            if (current.max_x > old.max_x)
                admit({old.max_x + 1, old.min_z, current.max_x, old.max_z});
        } else {
            admit(current);
        }
        previous = current;
    }
    return hits;
}

} // namespace khaoz::worlddata::map
