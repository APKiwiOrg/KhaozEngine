#pragma once

#include "membership_observer.hpp"
#include "roof_intent.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct roof_scene_limits {
    std::uint64_t prepared_bytes = std::uint64_t{64} * 1024 * 1024;
    std::uint64_t prepared_faces = 262144;
};

struct roof_scene {
    const map_effective_view& view;
    roof_intent_view intent;
    roof_scene_limits limits;
    bool complete_for_scope;
    bool whole_world_complete;
    scene_acquisition_admission* shared = nullptr;
};

struct roof_scene_header {
    std::uint64_t bytes = 0;
    std::uint64_t faces = 0;
    std::size_t cells = 0;
    std::size_t records = 0;
    std::size_t footprints = 0;
    std::size_t prisms = 0;
    std::size_t parts = 0;
};

struct roof_preparation_counts : membership_geometry_counts {
    roof_scene_header header;
    membership_demand_counts plan;
    std::size_t validation_peak_bytes = 0;
    std::size_t validation_raw_pieces = 0;
    std::size_t validation_shared_floors = 0;
    std::size_t validation_vertices = 0;
    std::size_t peak_validation_candidates = 0;
    std::size_t peak_validation_uncovered = 0;
    std::size_t validation_fragment_steps = 0;
    std::size_t retained_bytes = 0;
};

enum class roof_prepare_status : std::uint8_t {
    complete_for_scope,
    whole_world_complete,
    invalid,
    capacity_exceeded,
    not_representable,
};

enum class roof_capacity_limit : std::uint8_t { prepared_bytes, prepared_faces };

struct roof_capacity {
    roof_capacity_limit limit;
    std::uint64_t demand;
    std::uint64_t allowance;
    std::uint64_t used = 0;
};

struct roof_prepare_result;
class roof_evaluation_scratch;
struct roof_evaluation_state;

struct roof_observation {
    membership_status status;
    std::optional<std::string_view> space;
    space_read_witness witness;
    std::span<const roof_intent_row> rows;
    std::optional<membership_count_refusal> work_refusal = {};
    bool out_of_memory = false;
};

/// Shared immutable geometry and links. The captured acquisition and authored ids outlive the buffer.
class roof_evaluation_buffer {
  public:
    [[nodiscard]] static roof_prepare_result prepare(const roof_scene& scene, bool require_complete_policy = false,
                                                     scene_acquisition_admission::workspace* memory = nullptr);

    /// A question without memory answers capacity_exceeded and says so.
    [[nodiscard]] roof_observation evaluate(membership_frame_point point, roof_mode mode,
                                            roof_evaluation_scratch& scratch) const;

  private:
    friend class roof_evaluation_scratch;
    explicit roof_evaluation_buffer(std::shared_ptr<const roof_evaluation_state> state) noexcept;

    std::shared_ptr<const roof_evaluation_state> state_;
};

/// One worker owns the scratch and uses its result rows until its next question.
class roof_evaluation_scratch {
  public:
    explicit roof_evaluation_scratch(const roof_evaluation_buffer& buffer);
    explicit roof_evaluation_scratch(const roof_evaluation_buffer&&) = delete;

  private:
    friend class roof_evaluation_buffer;

    std::shared_ptr<const roof_evaluation_state> state_;
    membership_observer observer_;
    std::vector<roof_intent_row> rows_;
};

struct roof_prepare_result : refused_status<roof_prepare_status> {
    std::optional<roof_evaluation_buffer> buffer;
    std::optional<roof_preparation_counts> counts;
    std::optional<roof_capacity> capacity;
};

struct roof_resources {
    std::string_view digest;
    roof_intent_view intent;
};

struct roof_acquisition {
    const map_effective_view& view;
    std::optional<std::string_view> effective_digest;
};

struct roof_policy_result : refused_status<membership_status> {
    std::optional<std::string_view> space;
    space_read_witness witness;
    std::vector<roof_intent_row> rows;
    std::optional<roof_prepare_status> preparation_failure;
};

[[nodiscard]] roof_policy_result evaluate_roof_policy(const roof_resources& resources, const roof_acquisition& acquired,
                                                      membership_frame_point point, roof_mode mode);
[[nodiscard]] roof_policy_result evaluate_roof_policy(const roof_scene& scene, membership_frame_point point,
                                                      roof_mode mode);

} // namespace khaoz::worlddata::map
