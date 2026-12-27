#include "patch_read.hpp"

#include "water_domain_read.hpp"

namespace khaoz::worlddata::map::patch_wire {

water_domain read_water_domain(patch_storage& storage, node value) {
    return water_wire::read_domain(storage, value, "$");
}

} // namespace khaoz::worlddata::map::patch_wire
