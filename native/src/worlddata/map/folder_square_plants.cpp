#include "folder_square_plants.hpp"

#include "folder_refusal.hpp"

#include <cstddef>
#include <cstdint>
#include <utility>

namespace khaoz::worlddata::map {

plants_piece read_region_plants(folder_bytes bytes, const folder_file& name, const file_ref& file,
                                std::string_view map_id, const settings_layer& layer, folder_budget& budget) {
    auto piece = read_plants_piece(std::move(bytes), name.place, map_id, layer, budget);
    for (std::size_t at = 0; at < piece.chunks.size(); ++at) {
        const auto square = square_of_chunk(layer, piece.chunks[at]);
        if (!square_in_range(square) || region_of(square) != name.place) {
            folder_failure failure{folder_fault::other_owner, name, file};
            failure.line = 3 + 2 * std::uint64_t{at};
            throw folder_refused(failure);
        }
    }
    return piece;
}

} // namespace khaoz::worlddata::map
