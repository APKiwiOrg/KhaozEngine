#pragma once

#include "folder_pages.hpp"
#include "folder_pieces.hpp"
#include "opened_folder.hpp"
#include "shared_pieces.hpp"

#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// The files of a map folder, read for one window and shared with all others. Every hash comes out of the pages of the
/// opened map that the window gives, so an old and a new map never mix in it. A file that is wrong is not kept, and the
/// next window reads it again.
class square_store {
  public:
    /// The pages of one region, and an empty answer when it has no such page.
    [[nodiscard]] folder_answer<held_piece<region_page>> region(const opened_folder& map, square_place region,
                                                                folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<held_piece<reach_page>> reach(const opened_folder& map, square_place region,
                                                              folder_budget& budget) const noexcept;
    /// The two files of one square by its row on the page of its region. Empty when it has no such file.
    [[nodiscard]] folder_answer<held_piece<things_piece>> things(const opened_folder& map, const square_entry& square,
                                                                 folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<held_piece<ground_piece>> ground(const opened_folder& map, const square_entry& square,
                                                                 folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<held_piece<plants_piece>> plants(const opened_folder& map, square_place region,
                                                                 const settings_layer& layer, const file_ref& file,
                                                                 folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<std::vector<name_home>> find_name(const opened_folder& map, std::string_view name,
                                                                  folder_budget& budget) const noexcept;
    [[nodiscard]] store_counts counts() const noexcept { return pieces_.counts(); }

  private:
    template <typename Content, typename Read>
    [[nodiscard]] folder_answer<held_piece<Content>> take(const opened_folder& map, const folder_file& name,
                                                          const std::optional<file_ref>& file, folder_budget& budget,
                                                          const Read& read) const noexcept;

    shared_pieces pieces_;
};

} // namespace khaoz::worlddata::map
