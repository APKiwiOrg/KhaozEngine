#pragma once

#include "membership_cold_query.hpp"
#include "water_body.hpp"
#include "water_bounds_index.hpp"

#include <cstdint>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

enum class water_sample_status : std::uint8_t {
    dry,
    wet,
    missing_geometry,
    ambiguous,
    capacity_exceeded,
    not_representable,
    invalid
};

struct water_sample {
    water_sample_status status;
    membership_frame_point point;
    std::optional<std::string_view> body;
    std::optional<std::string_view> space;
    std::optional<std::string_view> medium;
    float lower_y;
    float upper_y;
    float nominal_y;
    bool free;
    std::optional<std::string_view> lower_boundary;
    std::optional<std::string> upper_boundary;
    std::optional<std::string> detail;
    space_read_witness witness;
    std::string_view digest;
    std::optional<water_region_fragment> fragment;
    std::optional<exact_point> exact;
};

class water_query_candidates {
  public:
    void add(std::size_t rank, const membership_rect* extent);
    void seal();
    [[nodiscard]] std::vector<std::size_t> containing(exact_xz point) const;

  private:
    std::optional<std::size_t> last_;
    std::vector<std::size_t> bounded_;
    std::optional<std::size_t> first_unknown_;
    std::vector<water_geometry::bounds> extents_;
    std::optional<water_bounds_index> index_;
};

struct water_query_entry {
    const water_body* authored;
    exact_value level;
    float nominal;
    std::optional<water_domain_shape> domain;
    std::optional<water_body_geometry> effective;
    water_sample_status failure = water_sample_status::dry;
    std::string detail;

    struct fragment {
        std::vector<const water_occupied_part*> parts;
        std::vector<const water_region*> regions;
        std::vector<const water_closed_contour*> contours;
    };

    std::optional<water_query_candidates> pieces;
    std::map<std::string, fragment, ordinal_less> fragments;
    void index_geometry();
    [[nodiscard]] bool contains(exact_xz point) const;
    [[nodiscard]] std::optional<water_region_kind> classify(std::string_view fragment_id, exact_xz point) const;
};

/// The query, its source and its prepared entries outlive the returned samples.
class water_query {
  public:
    water_query(const membership_cold_view& view, std::vector<water_query_entry> entries, std::string digest);
    water_query(const water_query&) = delete;
    water_query& operator=(const water_query&) = delete;
    water_query(water_query&&) noexcept = default;
    [[nodiscard]] std::string_view digest() const noexcept { return digest_; }
    [[nodiscard]] water_sample sample(membership_frame_point point, membership_cold_scratch& scratch) const;
    [[nodiscard]] water_sample sample_exact(exact_point point, membership_cold_scratch& scratch) const;
    [[nodiscard]] std::vector<water_sample> column(membership_frame_point point,
                                                   membership_cold_scratch& scratch) const;

  private:
    [[nodiscard]] water_sample fail(membership_frame_point point, water_sample_status status,
                                    std::optional<std::string> detail = {}) const;
    [[nodiscard]] water_sample from_observation(const membership_cold_observation& observation) const;
    [[nodiscard]] water_sample wet_at(membership_frame_point point, exact_point exact,
                                      const membership_occupied_part& interval, bool column) const;
    [[nodiscard]] const water_query_entry* unavailable(exact_xz point) const;

    const membership_cold_view& view_;
    std::vector<water_query_entry> bodies_;
    std::string digest_;
    std::map<std::string_view, water_query_candidates, ordinal_less> by_space_;
    water_query_candidates incomplete_;
    bool has_effective_ = false;
};

} // namespace khaoz::worlddata::map
