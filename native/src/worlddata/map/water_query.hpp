#pragma once

#include "membership_cold_query.hpp"
#include "water_body.hpp"

#include <cstdint>
#include <memory>
#include <memory_resource>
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
    std::optional<space_refusal> finding;
    std::vector<std::string_view> overlap_owners;
};

class water_query_candidates {
  public:
    void reserve_candidates(std::size_t count, scene_acquisition_admission::workspace& work);
    void add(std::size_t rank, const membership_rect* extent);
    void seal(scene_acquisition_admission::workspace& work);
    [[nodiscard]] std::uint64_t inventory() const noexcept;
    [[nodiscard]] std::vector<std::size_t> containing(exact_xz point) const;

  private:
    struct candidate {
        std::size_t rank;
        const membership_rect* extent;
    };

    struct node {
        membership_rect extent;
        std::uint32_t begin;
        std::uint32_t count;
        std::uint32_t left;
        std::uint32_t right;
    };

    std::uint32_t build(std::span<std::uint32_t> order, bool split_x);
    std::optional<std::size_t> last_;
    std::optional<std::size_t> first_unknown_;
    std::vector<candidate> candidates_;
    std::vector<std::uint32_t> order_;
    std::vector<node> tree_;
};

struct water_query_entry {
    const water_body* authored;
    exact_value level;
    float nominal;
    std::optional<water_domain_shape> domain;
    std::unique_ptr<std::uint64_t[]> limbs;
    std::size_t limb_count = 0;

    struct compiled {
        water_body_status status;
        std::string digest;
        std::optional<water_domain_shape> domain;
    };

    std::unique_ptr<compiled> effective;
    water_sample_status failure = water_sample_status::dry;
    std::string detail;
    std::optional<space_refusal> finding;

    struct region {
        water_region_kind kind;
        std::vector<surface_triangle> triangles;
        std::vector<water_polygon> semantic;
    };

    struct contour {
        wide_xz from;
        wide_xz to;
    };

    struct fragment {
        std::string id;
        std::vector<water_polygon> parts;
        std::vector<region> regions;
        std::vector<contour> contours;
    };

    std::optional<water_query_candidates> pieces;
    std::vector<fragment> fragments;
    [[nodiscard]] std::optional<std::size_t> fragment_rank(std::string_view id) const;
    void index_domain(scene_acquisition_admission::workspace& work);
    void keep_fragments(const water_body_geometry& body, scene_acquisition_admission::workspace& work);
    [[nodiscard]] const water_domain_shape* shape() const noexcept;
    [[nodiscard]] std::uint64_t compiled_inventory() const noexcept;
    [[nodiscard]] std::uint64_t index_inventory() const noexcept;
    [[nodiscard]] bool contains(exact_xz point) const;
    [[nodiscard]] std::optional<water_region_kind> classify(std::string_view fragment_id, exact_xz point) const;
};

/// The query, its source and its prepared entries outlive the returned samples.
class water_query {
  public:
    water_query(const membership_cold_view& view, std::vector<water_query_entry> entries, std::string_view digest,
                scene_acquisition_admission::workspace& preparation);
    water_query(const water_query&) = delete;
    water_query& operator=(const water_query&) = delete;
    water_query(water_query&&) = default;
    [[nodiscard]] std::uint64_t inventory() const noexcept;
    /// The query wrapper, its read digest and the uncharged resolved domains grow with authored bodies.
    [[nodiscard]] std::uint64_t excluded_inventory() const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept { return preparation_->bytes(); }
    [[nodiscard]] std::string_view digest() const noexcept { return digest_; }
    [[nodiscard]] water_sample sample(membership_frame_point point, membership_cold_scratch& scratch) const;
    [[nodiscard]] water_sample sample_exact(exact_point point, membership_cold_scratch& scratch) const;
    [[nodiscard]] std::vector<water_sample> column(membership_frame_point point,
                                                   membership_cold_scratch& scratch) const;

  private:
    [[nodiscard]] water_sample fail(membership_frame_point point, water_sample_status status,
                                    std::optional<std::string> detail = {},
                                    const std::optional<space_refusal>& finding = {}) const;
    [[nodiscard]] water_sample from_observation(const membership_cold_observation& observation) const;
    [[nodiscard]] water_sample wet_at(membership_frame_point point, exact_point exact,
                                      const membership_occupied_part& interval, bool column) const;
    [[nodiscard]] const water_query_entry* unavailable(exact_xz point) const;

    struct cover {
        std::string_view space;
        std::size_t rank;
    };

    struct spatial_index {
        std::string_view space;
        water_query_candidates candidates;
    };

    std::shared_ptr<const scene_acquisition_admission::retention> preparation_;
    const membership_cold_view& view_;
    std::vector<water_query_entry> bodies_;
    std::string digest_;
    std::vector<cover> covers_;
    std::vector<spatial_index> spatial_;
    water_query_candidates incomplete_;
    bool has_effective_ = false;
};

} // namespace khaoz::worlddata::map
