#include "map_plant_scan_case.hpp"

#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"

#include <algorithm>
#include <limits>

namespace map_plant_tests {
namespace {

constexpr std::array cell_sizes{0.25F, 0.5F, 1.0F, 1.5F, 0.3F, 0.1F};
constexpr std::array far_origins{1048576.0F, 16777216.0F, 134217728.0F, 1073741824.0F};

float chunk_edge(float origin, float cell_size, std::int32_t key) noexcept {
    return static_cast<float>(static_cast<double>(origin) +
                              static_cast<double>(key) * (32.0 * static_cast<double>(cell_size)));
}

} // namespace

scan_case::scan_case(scan_theme of, int index) {
    const khaoz::fp::FpScope scope;
    map_ground_tests::random_source dice(0x706c616e74ULL + static_cast<std::uint64_t>(of) * 0x100000001b3ULL, index);
    auto& raster = layer_;
    view.layer = &layer_;
    raster.cell_size = cell_sizes[static_cast<std::size_t>(dice.below(6))];
    raster.origin_x = static_cast<float>(dice.below(513) - 256) * 0.25F;
    raster.origin_z = static_cast<float>(dice.below(513) - 256) * 0.25F;
    if (of == scan_theme::far_away) {
        const auto far = far_origins[static_cast<std::size_t>(dice.below(4))];
        raster.origin_x += dice.chance(2) ? far : -far;
        raster.origin_z += dice.chance(2) ? far : 0.0F;
    }
    raster.width = 1 + dice.below(96);
    raster.depth = 1 + dice.below(96);
    if (!dice.chance(4)) {
        raster.width += 32;
        raster.depth += 32;
    }
    view.chunk.x = dice.chance(10) ? -1 : dice.below(2);
    view.chunk.z = dice.chance(10) ? -1 : dice.below(2);
    raster.seed = static_cast<std::int32_t>(static_cast<std::uint32_t>(dice.next()));
    const auto across = 3 + dice.below(15);
    const float side = 32.0F * raster.cell_size;
    raster.spacing = side / static_cast<float>(across);

    if (of == scan_theme::refusals) {
        switch (dice.below(9)) {
        case 0:
            view.chunk.x =
                dice.chance(2) ? std::numeric_limits<std::int32_t>::max() : std::numeric_limits<std::int32_t>::min();
            break;
        case 1:
            raster.cell_size = 0x1p126F;
            break;
        case 2:
            raster.spacing = 0x1p-100F;
            break;
        default:
            break;
        }
        const auto edge_count = across + 2 + dice.below(2);
        view.limits.candidates = edge_count * edge_count + dice.below(3) - 1;
    }

    samples_.reserve(9);
    for (std::int32_t z = 0; z < 3; ++z)
        for (std::int32_t x = 0; x < 3; ++x) {
            const auto state = dice.below(12);
            if (state < 2)
                continue;
            raster.chunks.push_back({{x, z}, {}, raster.chunks.size()});
            if (state == 2) {
                resident_.push_back(nullptr);
                continue;
            }
            auto& samples = samples_.emplace_back();
            for (auto& byte : samples) {
                const auto kind = dice.below(4);
                const auto value = kind == 0 ? 0 : kind == 1 ? 255 : dice.below(256);
                byte = static_cast<std::byte>(value);
            }
            resident_.push_back(&samples);
        }
    view.densities = resident_;

    if (of == scan_theme::area) {
        const float min_x = chunk_edge(raster.origin_x, raster.cell_size, view.chunk.x);
        const float min_z = chunk_edge(raster.origin_z, raster.cell_size, view.chunk.z);
        std::array<map::plant_rect, 2> at{};
        for (auto& corner : at) {
            const auto x = static_cast<std::int32_t>(min_x / raster.spacing) + dice.below(across + 2);
            const auto z = static_cast<std::int32_t>(min_z / raster.spacing) + dice.below(across + 2);
            const auto candidate =
                khaoz::worlddata::terrain::make_cover_candidate(scope, {x, z, raster.seed}, raster.spacing);
            corner = {candidate.world_x, candidate.world_z, candidate.world_x, candidate.world_z};
        }
        area = map::plant_rect{std::min(at[0].min_x, at[1].min_x), std::min(at[0].min_z, at[1].min_z),
                               std::max(at[0].max_x, at[1].max_x), std::max(at[0].max_z, at[1].max_z)};
        if (dice.chance(6)) {
            area->min_x += 3.0F * side;
            area->max_x += 3.0F * side;
        }
    }
}

} // namespace map_plant_tests
