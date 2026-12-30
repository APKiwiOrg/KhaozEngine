#include "water_cell_rounding.hpp"

#include "paint_clip.hpp"

#include <bit>
#include <limits>
#include <memory_resource>

namespace khaoz::worlddata::map {
namespace {

constexpr auto negative_bit = std::uint64_t{1} << 63U;

std::int64_t signed_order(std::uint64_t position) noexcept {
    return std::bit_cast<std::int64_t>(position ^ negative_bit);
}

} // namespace

std::int64_t water_cell_floor(const wide_rational& value) {
    exact_value exact;
    if (value.try_narrow(exact) == exact_status::ok)
        return exact.floor();

    auto& memory = *std::pmr::new_delete_resource();
    paint::arithmetic math(memory);
    const auto minimum = wide_rational::from(std::numeric_limits<std::int64_t>::min());
    const auto limit = minimum.negate();
    if (math.compare(value, minimum) < 0 || math.compare(value, limit) >= 0)
        throw paint::precision_error{};

    std::uint64_t low = 0;
    auto high = std::numeric_limits<std::uint64_t>::max();
    while (low < high) {
        const auto span = high - low;
        const auto middle = low + span / 2 + span % 2;
        if (math.compare(value, wide_rational::from(signed_order(middle))) >= 0)
            low = middle;
        else
            high = middle - 1;
    }
    return signed_order(low);
}

std::int64_t water_cell_ceiling(const wide_rational& value) {
    return std::bit_cast<std::int64_t>(std::uint64_t{0} - static_cast<std::uint64_t>(water_cell_floor(value.negate())));
}

} // namespace khaoz::worlddata::map
