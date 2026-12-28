#pragma once

#include "membership_point_kernel.hpp"
#include "membership_prepared_view.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_observation {
    membership_status status;
    std::optional<std::string_view> space;
    exact_point point;
    space_read_witness witness;
    std::optional<membership_count_refusal> work_refusal = {};
};

/// Mutable work belongs to one caller and one prepared view.
class membership_observer {
  public:
    explicit membership_observer(const membership_prepared_view& scene);
    explicit membership_observer(const membership_prepared_view&&) = delete;

    [[nodiscard]] membership_observation query(const map_effective_view& view, membership_frame_point point);
    void query(const map_effective_view& view, std::span<const membership_frame_point> points,
               std::span<membership_observation> into);

  private:
    friend class membership_observer_input;

    struct active_footprint {
        std::size_t space;
        const membership_bound_plan* lower;
        const membership_bound_plan* upper;
    };

    struct portal_band {
        const membership_portal_segment* bottom;
        const membership_portal_segment* top;
    };

    struct demand {
        std::size_t cell;
        std::size_t opening;
        bool counts_again = false;
    };

    [[nodiscard]] membership_observation observe(const fp::FpScope& fp, membership_frame_point point);
    [[nodiscard]] membership_status plan(const fp::FpScope& fp, exact_xz point);
    [[nodiscard]] bool validate_patch(std::size_t cell) noexcept;
    [[nodiscard]] membership_status validate_plan(const membership_bound_plan& bound) noexcept;
    [[nodiscard]] bool add_chain(const membership_portal_segment& part);
    void add_bound(const membership_bound_plan& part);
    [[nodiscard]] bool charge_faces() noexcept;
    [[nodiscard]] membership_status check_spans(const fp::FpScope& fp, std::size_t space,
                                                exact_xz point) const noexcept;
    void reset();

    const membership_prepared_view& scene_;
    map_effective_view indexed_;
    membership_scope scope_;
    exact_status scope_status_;
    membership_point_work work_;
    std::vector<active_footprint> active_;
    std::vector<portal_band> portal_bands_;
    std::vector<demand> demands_;
    std::vector<std::uint64_t> patch_stamps_;
    std::vector<std::uint64_t> cell_stamps_;
    std::vector<std::uint64_t> recount_stamps_;
    std::vector<std::uint64_t> opening_stamps_;
    std::vector<std::uint32_t> patch_faces_;
    std::uint64_t generation_ = 0;
    std::size_t validated_ = 0;
};

} // namespace khaoz::worlddata::map
