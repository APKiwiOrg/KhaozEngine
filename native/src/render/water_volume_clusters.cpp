#include "water_volume_clusters.hpp"

#include <algorithm>
#include <cstring>
#include <optional>

namespace khaoz::render {

void water_volume_clusters::build(std::span<const water_volume_record> records, const point_cluster_grid* grid) {
    diagnostics_ = {};
    used_ = 0;
    if (records.empty() || grid == nullptr)
        return;

    const auto kept = records.first(std::min<std::size_t>(records.size(), record_capacity));
    image_.resize(buffer_bytes / sizeof(uint32_t));
    used_ = records_start + kept.size() * record_words;
    diagnostics_.record_count = static_cast<uint32_t>(kept.size());
    diagnostics_.dropped_record_count = static_cast<uint32_t>(records.size() - kept.size());
    std::ranges::fill(std::span{image_}.first<records_start>(), 0U);
    std::memcpy(image_.data() + records_start, kept.data(), kept.size_bytes());

    candidates_.clear();
    const water_volume_ranges ranges(*grid);
    for (std::size_t i = 0; i < kept.size(); ++i) {
        const auto box = ranges.clip(kept[i]);
        if (!box)
            continue;
        if (const auto range = ranges.find(*box))
            candidates_.push_back({*box, *range, static_cast<uint32_t>(i)});
    }
    sweep_.run(std::span<const candidate>{candidates_}, [&](point_cluster_cell cell, std::span<const uint32_t> row) {
        pack_cluster(*grid, cell, row);
        return true;
    });
}

void water_volume_clusters::pack_cluster(const point_cluster_grid& grid, point_cluster_cell cell,
                                         std::span<const uint32_t> row) {
    const auto cluster = point_cluster_grid::cluster_index(cell);
    auto& header = image_[cluster];
    const auto numbers =
        std::span{image_}.subspan(point_cluster_grid::cluster_count + cluster * cluster_capacity, cluster_capacity);
    std::optional<water_volume_cell> volume;
    uint32_t count = 0;
    for (const auto entry : row) {
        const auto& source = candidates_[entry];
        if (!source.range.x.contains(cell.x))
            continue;
        if (!volume)
            volume.emplace(grid, cell);
        if (!volume->reaches(source.box))
            continue;
        if (count == cluster_capacity) {
            header = overflow_count;
            std::ranges::fill(numbers, 0U);
            ++diagnostics_.overflowed_cluster_count;
            return;
        }
        numbers[count++] = source.record;
    }
    header = count;
    diagnostics_.reference_count += count;
}

} // namespace khaoz::render
