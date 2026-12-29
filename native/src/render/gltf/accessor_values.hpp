#pragma once

#include "accessor_layout.hpp"
#include "byte_view.hpp"
#include "refusal.hpp"
#include "tables.hpp"

#include <cstdint>
#include <limits>
#include <vector>

namespace khaoz::render::gltf {

inline constexpr auto not_replaced = std::numeric_limits<std::uint32_t>::max();

[[nodiscard]] double load_component(const byte_view& bytes, std::uint64_t offset, component_type type);
[[nodiscard]] float decode(double raw, component_type type, bool normalized) noexcept;
[[nodiscard]] std::vector<std::uint32_t> replacements(const checked_accessor& accessor, subject at);

} // namespace khaoz::render::gltf
