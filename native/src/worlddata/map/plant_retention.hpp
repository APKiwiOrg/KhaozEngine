#pragma once

#include "plant_chunk_view.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

struct asset_descriptor;

class plant_retention {
  public:
    virtual ~plant_retention() = default;

    [[nodiscard]] virtual bool begin() noexcept = 0;
    [[nodiscard]] virtual bool sample(std::optional<std::string_view> support, const asset_descriptor& model) = 0;
    [[nodiscard]] virtual bool finish(std::size_t rows) noexcept = 0;
};

} // namespace khaoz::worlddata::map
