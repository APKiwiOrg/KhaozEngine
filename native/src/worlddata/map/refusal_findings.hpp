#pragma once

#include "refusal.hpp"

#include <vector>

namespace khaoz::worlddata::map {

/// The refusal of a check that collects: C# promotes the first finding and keeps all of them in their order.
struct findings_refusal {
    refusal first;
    std::vector<refusal> all;
};

} // namespace khaoz::worlddata::map
