#pragma once

#include "folder_scene_rows.hpp"
#include "membership_coordinates.hpp"
#include "space_effective_view.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::worlddata::map {

/// The records of the ground of a map by the place where they really stand, out of the squares that are loaded. It
/// loads nothing and lives as long as they do.
class folder_standing_records {
  public:
    /// All of them outlive this. The budget keeps the charge for the boxes.
    folder_standing_records(folder_scene_rows& rows, folder_reading& reading, folder_budget& budget) noexcept
        : rows_(rows), reading_(reading), budget_(budget) {}
    folder_standing_records(const folder_standing_records&) = delete;
    folder_standing_records& operator=(const folder_standing_records&) = delete;
    ~folder_standing_records() { budget_.release(charged_); }

    /// The records whose shape touches a window in metres of the world, whatever ground lies under them, in the order
    /// of their patches and names. A room has no shape, and of its ring only the inside counts.
    [[nodiscard]] row_answer<std::vector<record_ref>> over(const membership_rect& window);

  private:
    struct standing_record {
        const topology_record* record;
        const folder_patch* holder;
    };
    /// The box around a record, or nothing when it covers no ground. Many windows ask about the same records.
    struct known_box {
        const topology_record* record;
        std::optional<membership_rect> box;
    };
    class places;

    /// The records that can touch a window: all of the squares under it, and those that a row names there.
    [[nodiscard]] row_answer<std::vector<standing_record>> near(const scene_box& box, growing_room& lists);
    [[nodiscard]] const known_box* known(const topology_record* record) const noexcept;
    /// Works out the boxes that are not known yet.
    void add_boxes(const std::vector<standing_record>& records, places& stand);

    folder_scene_rows& rows_;
    folder_reading& reading_;
    folder_budget& budget_;
    /// In the order of their places in memory.
    std::vector<known_box> boxes_;
    std::uint64_t charged_ = 0;
};

} // namespace khaoz::worlddata::map
