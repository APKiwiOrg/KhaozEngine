#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/water_mask.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <span>
#include <vector>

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

khaoz_tiles_water_body body_record(const water_body& body) noexcept {
    return {0.0F, body.rectangle_offset, body.rectangle_count, 0, {}};
}

khaoz_tiles_water_rectangle rectangle_record(const water_rectangle& rectangle) noexcept {
    return {rectangle.x, rectangle.z, rectangle.width, rectangle.height};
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
        std::array<output_range, 2> destinations;
        if (inputs.back().valid)
            destinations = {output_range(buffers->bodies, buffers->body_capacity),
                            output_range(buffers->rectangles, buffers->rectangle_capacity)};
        if (!clear_product_records(inputs, destinations, counts, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_mask(mask, mode); status != KHAOZ_OK)
            return status;

        const auto product = cover_water_mask({std::span(mask->cells, mask->cell_count), mask->width, mask->height},
                                              static_cast<mask_mode>(mode));
        std::vector<khaoz_tiles_water_body> bodies(product.bodies.size());
        std::ranges::transform(product.bodies, bodies.begin(), body_record);
        std::vector<khaoz_tiles_water_rectangle> rectangles(product.rectangles.size());
        std::ranges::transform(product.rectangles, rectangles.begin(), rectangle_record);
        return copy_product(
            {{bodies, buffers->bodies, buffers->body_capacity, {counts->bodies_written, counts->bodies_required}},
             {rectangles,
              buffers->rectangles,
              buffers->rectangle_capacity,
              {counts->rectangles_written, counts->rectangles_required}}});
    });
}
