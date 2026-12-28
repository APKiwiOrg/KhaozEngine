#pragma once

#include "membership_bound_context.hpp"

#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_boundary_identity {
    std::string_view owner;
    std::string_view role;
    std::string_view digest;
};

struct membership_occupied_part {
    std::string_view space;
    std::string_view owner;
    exact_value lower;
    std::optional<exact_value> upper;
    membership_boundary_identity floor;
    membership_boundary_identity ceiling;
    std::vector<std::string_view> path;
    std::optional<record_ref> authored_parent;
    bool portal = false;
};

struct membership_cold_observation : refused_status<membership_status> {
    membership_cold_observation() noexcept : refused_status(membership_status::outside) {}

    membership_frame_point presentation{};
    exact_point point;
    space_read_witness witness;
    std::optional<std::string_view> space;
    std::vector<std::string_view> parents;
    std::vector<std::string_view> domain_keys;
    std::optional<space_legacy_tag> legacy;
    std::optional<membership_occupied_part> selected;
    std::vector<std::string_view> overlap_owners;
};

/// The digest of one boundary. A view makes each once and keeps it.
[[nodiscard]] std::variant<std::string, membership_cold_failure>
occupied_boundary(const map_effective_view& view, std::string_view owner, std::string_view role);
/// The identity of a part that carries its boundaries, empty otherwise. Made when somebody asks.
[[nodiscard]] std::string occupied_fragment(const membership_occupied_part& part);
[[nodiscard]] std::string_view canonical_boundary_id(const bound_ref& bound) noexcept;

} // namespace khaoz::worlddata::map
