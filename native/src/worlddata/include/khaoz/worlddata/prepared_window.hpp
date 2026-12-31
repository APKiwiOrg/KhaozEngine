#pragma once

#include "khaoz/khaoz_core.h"
#include "khaoz/worlddata/tiles_read.hpp"

#include <array>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <utility>

namespace khaoz::worlddata {

/// Where the translation of a plant stands. World rows are float32 metres of the map. Local rows count from the anchor.
enum class plant_space : std::uint8_t { world, anchor_local };

/// The rows of one plant chunk. Every span lives as long as the share that it came from.
struct plant_chunk_view {
    /// Sixteen float32, row major, the translation in the fourth row, as System.Numerics.Matrix4x4.
    std::span<const tiles::world_matrix> transforms;
    /// One for each row, from 0 up to but not including 1. A row is thinned out in the order of its rank.
    std::span<const float> ranks;
    /// One for each row, an index into models.
    std::span<const std::int32_t> model_indices;
    /// The number of each model of this chunk in the model table of the window.
    std::span<const std::uint32_t> models;
    std::array<std::int64_t, 3> anchor;
    plant_space space;
};

/// A share of one plant chunk of a window, and of nothing else.
class prepared_plant_chunk {
  public:
    [[nodiscard]] const plant_chunk_view& view() const noexcept { return *view_; }

  private:
    friend khaoz_status share_plant_chunk(std::uint64_t window, std::uint32_t chunk,
                                          std::optional<prepared_plant_chunk>& share) noexcept;
    explicit prepared_plant_chunk(std::shared_ptr<const plant_chunk_view> rows) noexcept : view_(std::move(rows)) {}

    std::shared_ptr<const plant_chunk_view> view_;
};

/// Shares one plant chunk of the window behind a token. KHAOZ_ERROR_STALE_HANDLE also when C# has dropped the chunk,
/// KHAOZ_ERROR_WRONG_KIND, and KHAOZ_ERROR_INVALID_ARGUMENT for a chunk number past the end.
[[nodiscard]] khaoz_status share_plant_chunk(std::uint64_t window, std::uint32_t chunk,
                                             std::optional<prepared_plant_chunk>& share) noexcept;

} // namespace khaoz::worlddata
