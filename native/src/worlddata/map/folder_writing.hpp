#pragma once

#include "folder_answers.hpp"
#include "folder_name_pages.hpp"
#include "folder_names.hpp"
#include "folder_pages.hpp"
#include "folder_pieces.hpp"
#include "folder_rows.hpp"

#include <cstdint>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// How a page names a file with this content.
[[nodiscard]] file_ref file_ref_of(std::string_view text);

/// Each writes the only bytes of one file. The rows stand in the order of the format already. The map id and the
/// layer id are the exact bytes of quoted texts. Throws folder_refused for a file over its limit.
[[nodiscard]] std::string write_things(square_place square, std::string_view map_id, std::int32_t mark,
                                       const square_rows& rows, folder_budget& budget);
/// The floors are the rows of the same square, and only say which of them a ground over its limit is about.
[[nodiscard]] std::string write_ground(square_place square, std::string_view map_id,
                                       std::span<const std::string_view> patches, folder_budget& budget,
                                       std::span<const std::string_view> floors = {});
[[nodiscard]] std::string write_plants(square_place region, std::string_view map_id, const settings_layer& layer,
                                       std::span<const plant_row> chunks, folder_budget& budget);
[[nodiscard]] std::string write_start(const start_page& page, folder_budget& budget);
[[nodiscard]] std::string write_region(square_place region, std::string_view map_id, const region_page& page,
                                       folder_budget& budget);
/// Both lists are sorted by square.
[[nodiscard]] std::string write_reach(square_place region, std::string_view map_id, std::span<const reach_entry> things,
                                      std::span<const name_entry> names, folder_budget& budget);
[[nodiscard]] std::string write_reach(square_place region, std::string_view map_id, std::span<const reach_entry> things,
                                      std::span<const name_entry> names, std::span<const plant_entry> plants,
                                      std::span<const back_entry> backs, folder_budget& budget);
[[nodiscard]] std::string write_places(square_place region, std::string_view map_id,
                                       std::span<const place_entry> places, folder_budget& budget);
[[nodiscard]] std::string write_ids(std::int64_t n, std::string_view map_id, std::span<const id_entry> ids,
                                    folder_budget& budget);
/// The name of the file is the page of a region or a numbered page.
[[nodiscard]] std::string write_numbers(const folder_file& name, std::string_view map_id,
                                        std::span<const number_entry> numbers, folder_budget& budget);
[[nodiscard]] std::string write_models(std::string_view map_id, std::span<const model_entry> models,
                                       folder_budget& budget);

} // namespace khaoz::worlddata::map
