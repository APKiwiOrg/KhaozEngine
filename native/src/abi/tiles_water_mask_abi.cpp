#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_water_io.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <span>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

khaoz_status check_mask(const khaoz_tiles_mask_desc* mask, std::uint8_t mode) noexcept {
    if (const auto status = check_descriptor(mask); status != KHAOZ_OK)
        return status;
    const bool valid =
        mode <= KHAOZ_TILES_MASK_COMPONENTS && mask->reserved == 0 && mask->width >= 0 && mask->height >= 0 &&
        std::int64_t{mask->width} * mask->height == mask->cell_count &&
        std::ranges::all_of(std::span(mask->cells, mask->cell_count), [](std::uint8_t cell) { return cell <= 1; });
    return valid ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_water_mask_rectangles(const khaoz_tiles_mask_desc* mask, std::uint8_t mode,
                                                          const khaoz_tiles_water_buffers* buffers,
                                                          khaoz_tiles_water_counts* counts,
                                                          khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const output_range cells =
            sized_descriptor(mask) ? output_range(mask->cells, mask->cell_count) : output_range();
        const std::array inputs{output_range(mask), cells, output_range(buffers)};
        if (!clear_product_records(inputs, water_destinations(buffers), counts, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_mask(mask, mode); status != KHAOZ_OK)
            return status;

        const auto product = cover_water_mask({std::span(mask->cells, mask->cell_count), mask->width, mask->height},
                                              static_cast<mask_mode>(mode));
        return copy_water(product, false, *buffers, *counts);
    });
}
