#pragma once

#include "plant_chunk_summary.hpp"
#include "scene_foliage_window.hpp"
#include "scene_plant_chunk.hpp"
#include "window_preparation.hpp"

#include "khaoz/worlddata/prepared_window.hpp"

namespace khaoz::worlddata::map {

struct window_plant_limits {
    std::int32_t owner_candidates = 1'048'576;
    /// Without them only the ledger bounds the scopes and faces of a chunk.
    std::optional<scene_plant_limits> declared{};
};

struct window_plant_key {
    std::uint32_t layer{};
    foliage::coord chunk{};
};

/// What all chunks of a window are made from.
struct window_plant_capture {
    scene_acquisition_admission::workspace charge;
    std::shared_ptr<const scene_foliage_kernel> kernel;
    scene_witness witness;
    std::string snapshot;
    std::vector<std::string> layers;
    std::vector<window_plant_key> chunks;
};

[[nodiscard]] window_plant_capture capture_window_plants(window_inputs& window, std::int32_t owner_candidates,
                                                         scene_foliage_discovery_work& work);

/// One chunk with its own charge, so that it may go before the window or stay after it.
struct window_plant_chunk {
    scene_acquisition_admission::workspace charge;
    window_plant_key key;
    plant_columns columns;
    plant_work work;
    std::string digest;
    std::vector<std::uint32_t> models{};
    /// Reads from the lists above.
    worlddata::plant_chunk_view view{};
};

struct window_plant_rows {
    scene_acquisition_admission::workspace charge;
    scene_witness witness{};
    std::string snapshot{};
    std::vector<std::string> layers{};
    /// The ids of the models of all chunks in ordinal order.
    std::vector<std::string> models{};
    std::vector<std::shared_ptr<const window_plant_chunk>> chunks{};
};

/// The plants of a window: one capture of their inputs, then one chunk for each piece.
class window_plants final : public window_product {
  public:
    explicit window_plants(const window_plant_limits& limits = {}) noexcept : limits_(limits) {}

    /// Null until the window is whole.
    [[nodiscard]] const window_plant_rows* rows() const noexcept { return whole() ? rows_.get() : nullptr; }
    /// Hands the rows of a whole window over, once.
    [[nodiscard]] std::unique_ptr<window_plant_rows> take() noexcept { return whole() ? std::move(rows_) : nullptr; }
    /// Also tells how far a refused window came.
    [[nodiscard]] const scene_foliage_discovery_work& work() const noexcept { return work_; }

  private:
    [[nodiscard]] bool joins(window_step step) const noexcept override;
    [[nodiscard]] bool advance(window_step step, window_inputs& window) override;
    void discard() noexcept override;

    [[nodiscard]] scene_plant_limits chunk_limits(window_inputs& window) const;
    void make_chunk(window_inputs& window);
    void number_models();
    void finish_rows();

    window_plant_limits limits_;
    scene_foliage_discovery_work work_;
    std::int64_t samples_ = 0;
    std::uint64_t chunk_bytes_ = 0;
    std::unique_ptr<window_plant_capture> capture_;
    /// The chunks until all of them are there, since only then their models have numbers.
    std::vector<std::shared_ptr<window_plant_chunk>> made_;
    std::unique_ptr<window_plant_rows> rows_;
};

} // namespace khaoz::worlddata::map
