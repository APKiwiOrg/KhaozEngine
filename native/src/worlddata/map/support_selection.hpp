#pragma once

#include "membership_cold_query.hpp"

#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

enum class support_status : std::uint8_t {
    supported,
    legacy_fallback,
    no_support,
    missing_geometry,
    ambiguous,
    capacity_exceeded,
    not_representable,
    invalid,
    context_unprepared,
};

struct support_face_key {
    std::string_view owner;
    patch_key_view patch;
    std::uint16_t cell;
    std::uint8_t parent;
    std::uint16_t child;
    boundary_side side = boundary_side::front;

    bool operator==(const support_face_key&) const noexcept = default;
};

struct support_request {
    membership_frame_point point;
    std::optional<std::string_view> surface;
    std::optional<std::string_view> space;
    std::optional<support_face_key> current;
    float step_up = 0;
    float drop_down = 0;
    std::optional<float> slope;
};

struct support_candidate {
    support_face_key face;
    exact_value height;
    float3 normal;
    std::optional<std::string_view> space;
    std::optional<record_ref> via;
};

struct support_result : refused_status<support_status> {
    space_read_witness witness;
    std::optional<support_face_key> face;
    float world_y = 0;
    std::optional<float3> normal;
    std::optional<space_legacy_tag> legacy;
    std::optional<std::string_view> space;
    std::optional<record_ref> via;
    std::vector<std::string_view> overlap_owners{};
};

struct support_outcome {
    support_result result;
    std::vector<support_candidate> candidates;
};

struct support_candidate_buffer {
    support_status status;
    std::size_t count;
    std::size_t required;
    space_read_witness witness;
};

[[nodiscard]] support_outcome select_support(const membership_cold_view& view, const support_request& request,
                                             bool named_surface_only = false, std::optional<exact_point> point = {},
                                             const membership_bound_context* shared = nullptr,
                                             membership_context_preparation preparation = {});
[[nodiscard]] support_candidate_buffer copy_support_candidates(const support_outcome& result,
                                                               std::span<support_candidate> into) noexcept;

} // namespace khaoz::worlddata::map
