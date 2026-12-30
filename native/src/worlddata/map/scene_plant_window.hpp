#pragma once

#include "scene_acquisition.hpp"
#include "scene_foliage_window.hpp"
#include "scene_plant_chunk.hpp"

#include <memory>
#include <optional>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct scene_plant_window_limits {
    /// demand.foliage holds the context ceilings. Its paint ceiling bounds the acquisition too.
    scene_acquisition_limits scene{};
    std::int32_t owner_candidates = 1'048'576;
};

/// MapFoliageContextWork without the two counts of managed calls.
struct scene_plant_window_work {
    std::uint64_t source_bytes{};
    std::uint64_t chunks{};
    std::uint64_t placements{};
    std::uint64_t patches{};
    std::uint64_t paint_targets{};
};

struct scene_plant_window_failure {
    plant_status status = plant_status::invalid;
    std::optional<refusal> detail{};
    std::optional<refusal> capacity{};
    scene_plant_window_work work{};
};

struct scene_plant_window_chunk {
    std::uint32_t layer{};
    foliage::coord key{};
};

/// What the window keeps of one chunk.
struct scene_plant_rows {
    plant_columns columns{};
    plant_work work{};
    std::string digest{};
};

class scene_plant_window;
using scene_plant_window_result = std::variant<std::unique_ptr<scene_plant_window>, scene_plant_window_failure>;

/// The plants of one window: captured inputs, then one chunk per call, all under one byte allowance.
class scene_plant_window {
  public:
    [[nodiscard]] static scene_plant_window_result capture(const open_map& map,
                                                           const std::shared_ptr<const scene_generation>& generation,
                                                           const scene_scope& scope,
                                                           const scene_plant_window_limits& limits = {}) noexcept;

    [[nodiscard]] const scene_witness& witness() const noexcept { return witness_; }
    [[nodiscard]] const std::string& snapshot_id() const noexcept { return snapshot_; }
    [[nodiscard]] const scene_plant_window_work& work() const noexcept { return work_; }
    [[nodiscard]] std::span<const std::string> layers() const noexcept { return layers_; }
    [[nodiscard]] std::span<const scene_plant_window_chunk> chunks() const noexcept { return chunks_; }
    /// The chunks made so far, in the order of chunks().
    [[nodiscard]] std::size_t made() const noexcept { return rows_.size(); }
    [[nodiscard]] const scene_plant_rows& rows(std::size_t chunk) const noexcept { return *rows_[chunk]; }
    [[nodiscard]] scene_admission_counts admitted() const { return admission_->counts(); }

    /// Makes the next chunk, if one is left. A refused chunk ends the window: its rows and inputs go, and this and
    /// every later call returns the refusal. The inputs also go with the last chunk.
    [[nodiscard]] const scene_plant_window_failure* generate_next(scene_plant_limits limits = {}) noexcept;

  private:
    explicit scene_plant_window(const scene_acquisition_limits& limits);

    [[nodiscard]] std::optional<scene_plant_window_failure>
    acquire(const open_map& map, const std::shared_ptr<const scene_generation>& generation,
            const scene_foliage_window& planned);
    void release_inputs();
    [[nodiscard]] const scene_plant_window_failure* refuse(scene_plant_window_failure failure) noexcept;

    // The charges go before the ledger that they count on.
    std::unique_ptr<scene_acquisition_admission> admission_;
    scene_acquisition_admission::workspace kept_;
    scene_acquisition_admission::workspace inputs_;
    std::shared_ptr<const scene_foliage_kernel> kernel_;
    scene_witness witness_;
    std::string snapshot_;
    scene_plant_window_work work_;
    std::vector<std::string> layers_;
    std::vector<scene_plant_window_chunk> chunks_;
    std::vector<std::unique_ptr<const scene_plant_rows>> rows_;
    std::optional<scene_plant_window_failure> failed_;
};

} // namespace khaoz::worlddata::map
