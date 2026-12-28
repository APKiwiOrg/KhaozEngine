#include "patch_read.hpp"

#include "water_domain_read.hpp"

#include <numeric>

namespace khaoz::worlddata::map::water_wire {

lattice_unit make_unit(std::int32_t numerator, std::int32_t denominator) {
    if (numerator <= 0 || denominator <= 0)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path(numerator <= 0 ? "numerator" : "denominator")
                   .actual_integer(numerator <= 0 ? numerator : denominator)
                   .minimum_integer(1));
    if (std::gcd(numerator, denominator) != 1)
        reject(refusal(refusal_reason::surface_unit_unreduced).numerator(numerator).denominator(denominator));
    return {numerator, denominator};
}

} // namespace khaoz::worlddata::map::water_wire

namespace khaoz::worlddata::map::patch_wire {

water_domain read_water_domain(patch_storage& storage, node value) {
    return water_wire::read_domain(storage, value, "$");
}

} // namespace khaoz::worlddata::map::patch_wire
