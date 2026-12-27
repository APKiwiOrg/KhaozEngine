#pragma once

#include "refusal.hpp"

#include <optional>
#include <vector>

namespace khaoz::worlddata::map {

enum class local_patch_field : std::uint8_t {
    rotation,
    flags,
    cut,
    topology,
    presence,
    corner,
    corner_x,
    corner_z,
    edge,
    cell_x,
    cell_z,
    edge_value,
    segments
};

struct local_patch_issue {
    refusal_reason reason;
    local_patch_field field;
    std::int32_t index;
    std::int32_t x = 0;
    std::int32_t z = 0;
    std::int32_t scalar = 0;
    std::uint8_t edge = 0;
};

struct patch_rectangle;

class patch_findings {
  public:
    patch_findings() = default;
    patch_findings(patch_key_view key, const patch_rectangle& rectangle,
                   std::vector<local_patch_issue> issues) noexcept;
    [[nodiscard]] std::size_t size() const noexcept { return issues_.size(); }
    [[nodiscard]] std::optional<refusal> at(std::size_t index) const noexcept;

  private:
    refusal_key key_;
    std::int32_t width_ = 0;
    std::int32_t depth_ = 0;
    std::vector<local_patch_issue> issues_;
};

} // namespace khaoz::worlddata::map
