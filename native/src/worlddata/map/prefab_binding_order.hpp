#pragma once

#include "prefab_records.hpp"

#include <tuple>

namespace khaoz::worlddata::map {

[[nodiscard]] inline auto prefab_binding_fields(const prefab_binding& value) noexcept {
    return std::tie(value.child.kind, value.child.key, value.world_id, value.numeric_id, value.removed);
}

} // namespace khaoz::worlddata::map
