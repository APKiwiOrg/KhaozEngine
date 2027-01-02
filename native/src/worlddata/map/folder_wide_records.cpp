#include "folder_wide_records.hpp"

#include "canonical_text.hpp"

namespace khaoz::worlddata::map {

std::optional<wide_record> wide_record_of(std::string_view id, const reach_area& area) {
    const auto squares = area.squares();
    if (squares <= max_quiet_record_squares)
        return std::nullopt;
    return wide_record{canonical_decoded(id), squares, area.first, area.last};
}

std::string describe(const wide_record& record) {
    const auto corner = [](square_place at) { return std::to_string(at.x) + ", " + std::to_string(at.z); };
    return "record " + record.id + " lies over " + std::to_string(record.squares) + " squares, from " +
           corner(record.first) + " to " + corner(record.last) + ", and each of them gets a row for it";
}

} // namespace khaoz::worlddata::map
