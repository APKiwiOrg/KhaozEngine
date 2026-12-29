#pragma once

#include "water_block.hpp"
#include "water_containment.hpp"
#include "water_region_builder.hpp"

#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <variant>

namespace khaoz::worlddata::map {

enum class water_body_status : std::uint8_t { complete, incomplete, capacity_exceeded, not_representable, invalid };

struct water_body_geometry {
    const water_body* body;
    const water_medium* medium;
    float level;
    water_body_status status = water_body_status::complete;
    std::string detail;
    std::optional<space_refusal> finding;
    std::optional<uint128> requested_capacity;
    std::optional<float> deepest;
    std::optional<scene_box> bounds;
    water_work work{};
    std::string digest;
    std::optional<water_domain_shape> domain;
    std::map<std::string_view, water_footprint_result, ordinal_less> footprints;
    std::unique_ptr<water_exact_storage> limb_storage;
    std::unique_ptr<const water_occupied_storage> occupied;
    water_region_geometry regions;
    std::vector<record_ref> relation_reads;
    bool uses_occupied = false;
};

struct water_effective_domain {
    exact_value level;
    water_domain_shape shape;
    std::string transform_digest;
};

struct water_body_input {
    const water_body& authored;
    std::span<const water_medium> media;
    const resource_pose* pose = nullptr;
    std::optional<std::span<const space_footprint* const>> declared = std::nullopt;
    scene_acquisition_admission::workspace* scene = nullptr;
    std::pmr::memory_resource* limbs = std::pmr::new_delete_resource();
    scene_acquisition_admission::workspace* limb_work = nullptr;
};

using water_body_result = std::variant<water_body_geometry, refusal>;

[[nodiscard]] water_body_result compile_water_body(const fp::FpScope& scope, const map_effective_view& view,
                                                   const water_body_input& input, const water_work_limits& limits,
                                                   std::optional<water_effective_domain> cell = std::nullopt);

[[nodiscard]] water_body_result compile_water_body(const fp::FpScope& scope, const map_effective_view& view,
                                                   const water_body_input& input, const water_work_limits& limits,
                                                   std::optional<water_effective_domain> cell,
                                                   const water_body* published);

[[nodiscard]] bool water_uses_occupied(const fp::FpScope& scope, const map_effective_view& view,
                                       const water_body_input& input, water_domain_shape& shape);
[[nodiscard]] std::string water_domain_issue_text(const refusal& problem);
[[nodiscard]] std::string_view water_body_status_name(water_body_status status) noexcept;
[[nodiscard]] std::string_view water_region_kind_name(water_region_kind kind) noexcept;
[[nodiscard]] std::string water_body_manifest(const fp::FpScope& scope, const water_body& body);
[[nodiscard]] std::string water_medium_manifest(const fp::FpScope& scope, const water_medium& medium);
[[nodiscard]] std::string water_effective_manifest(const fp::FpScope& scope, const water_body& body,
                                                   const effective_transform& transform);
[[nodiscard]] std::string water_compilation_digest(const fp::FpScope& scope, const map_effective_view& view,
                                                   const water_body_geometry& result, std::string_view transform,
                                                   exact_value exact_level);

[[nodiscard]] std::string water_rational_text(const wide_rational& value);
[[nodiscard]] std::string water_rational_text(exact_value value);

} // namespace khaoz::worlddata::map
