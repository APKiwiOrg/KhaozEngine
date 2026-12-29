#pragma once

#include "prism_coverage_work.hpp"

#include "membership_occupied.hpp"
#include "water_refinement.hpp"

#include <map>
#include <memory>
#include <optional>
#include <ranges>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

using water_part_height = std::variant<exact_value, surface_triangle>;

struct water_part_boundary {
    membership_boundary_identity identity;
    std::optional<water_part_height> height;
};

struct water_occupied_part {
    std::string_view space;
    water_part_boundary lower;
    water_part_boundary upper;
    std::vector<wide_xz> polygon;
    std::vector<std::string_view> path;
    std::optional<record_ref> parent;
};

[[nodiscard]] std::string water_fragment_identity(const water_occupied_part& part);
[[nodiscard]] wide_rational water_boundary_height(water_exact_storage& storage, const water_part_boundary& boundary,
                                                  const wide_xz& point);

struct water_room_volume {
    std::string_view space;
    record_ref parent;
    water_part_boundary lower;
    water_part_boundary upper;
    std::span<const wide_xz> polygon;
};

class water_occupied_collector {
  public:
    water_occupied_collector(water_exact_storage& storage, const space_refinement_limits& limits,
                             scene_acquisition_admission::workspace* work = nullptr,
                             prism_coverage::occupied_clip_work* clips = nullptr)
        : storage_(storage), limits_(limits), clips_(clips),
          work_([work]() -> std::optional<scene_acquisition_admission::workspace> {
              if (!work)
                  return std::nullopt;
              auto rows = work->subscope();
              rows.reserve(space_index_bytes);
              return rows;
          }()) {}

    void append(water_occupied_part description, std::span<const wide_xz> normalized);
    [[nodiscard]] auto parts() const noexcept {
        return parts_ | std::views::transform([](const auto& row) -> const water_occupied_part& { return *row; });
    }
    [[nodiscard]] std::span<const std::size_t> for_space(std::string_view space) const noexcept;
    [[nodiscard]] std::vector<water_occupied_part> take(scene_acquisition_admission::workspace* keep = nullptr) &&;
    [[nodiscard]] prism_coverage::occupied_clip_work* clips() const noexcept { return clips_; }
    [[nodiscard]] scene_acquisition_admission::workspace* workspace() noexcept { return work_ ? &*work_ : nullptr; }

  private:
    water_exact_storage& storage_;
    const space_refinement_limits& limits_;
    prism_coverage::occupied_clip_work* clips_;
    struct space_rows {
        std::vector<std::size_t> ranks;
        std::size_t slots = 0;
    };

    static constexpr std::uint64_t space_index_bytes = 80;
    std::optional<scene_acquisition_admission::workspace> work_;
    std::vector<std::unique_ptr<water_occupied_part>> parts_;
    std::map<std::string_view, space_rows, std::less<>> by_space_;
    std::size_t slots_ = 0;
    std::uint64_t part_inventory_ = 0;
    std::int64_t vertices_ = 0;
};

void carve_water_part(water_occupied_collector& target, const water_occupied_part& parent,
                      const water_occupied_part& child, water_pair_budget& budget);
void intersect_water_room(water_occupied_collector& target, const water_occupied_part& parent,
                          const water_room_volume& room, water_pair_budget& budget);

} // namespace khaoz::worlddata::map
