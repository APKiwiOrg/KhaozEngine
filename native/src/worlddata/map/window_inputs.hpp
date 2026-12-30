#pragma once

#include "scene_acquisition.hpp"
#include "scene_manifest.hpp"

#include <cstdint>
#include <exception>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// scoped_scene_status with the answers that only a chunk of plants gives.
enum class window_status : std::uint8_t {
    complete,
    incomplete,
    missing,
    corrupt,
    stale,
    capacity_exceeded,
    not_representable,
    invalid,
    out_of_memory,
    missing_support,
    partial_residency,
    ambiguous
};

[[nodiscard]] window_status window_status_of(scene_status status) noexcept;
[[nodiscard]] window_status window_status_of(scoped_scene_status status) noexcept;

/// Ends the window with the first refusal.
struct window_refused final : std::exception {
    window_refused(window_status answer, std::optional<refusal> cause, std::optional<refusal> exceeded) noexcept;
    /// A refused ceiling is its own detail.
    window_refused(window_status answer, const std::optional<refusal>& cause) noexcept;

    window_status status;
    std::optional<refusal> detail;
    std::optional<refusal> capacity;
};

/// What every product of one window reads from: one generation, one scope, one ledger and one pair of comparisons of
/// map.json.
class window_inputs {
  public:
    window_inputs(const open_map& map, std::shared_ptr<const scene_generation> generation, const scene_scope& scope,
                  const scene_acquisition_limits& limits);
    window_inputs(const window_inputs&) = delete;
    window_inputs& operator=(const window_inputs&) = delete;

    [[nodiscard]] window_manifest& manifest() noexcept { return manifest_; }
    [[nodiscard]] const std::shared_ptr<const scene_generation>& generation() const noexcept { return generation_; }
    [[nodiscard]] const scene_scope& scope() const noexcept { return scope_; }
    [[nodiscard]] scene_acquisition_admission& ledger() noexcept { return ledger_; }
    [[nodiscard]] scene_admission_counts admitted() const { return ledger_.counts(); }
    /// Acquires the scene of the whole window. Only the first call does.
    void acquire_window_scene();
    [[nodiscard]] const scene_acquisition_result& scene() const noexcept { return scene_; }
    void release_scene() noexcept { scene_ = {}; }
    /// The bytes that count against the ledger now.
    [[nodiscard]] std::uint64_t held() const;

  private:
    window_manifest manifest_;
    std::shared_ptr<const scene_generation> generation_;
    scene_scope scope_;
    std::vector<surface_role> roles_;
    std::vector<std::string> spaces_;
    std::vector<std::string_view> space_names_;
    scene_acquisition_admission ledger_;
    scene_acquisition_result scene_;
};

} // namespace khaoz::worlddata::map
