#pragma once

#include "file_admission.hpp"
#include "read_types.hpp"

namespace khaoz::worlddata::tiles {

struct verified_region_file {
    std::vector<std::byte> bytes;
    std::string source;
    bool staged = false;
};

[[nodiscard]] khaoz_status read_region_file(std::u16string_view directory, region_coord key,
                                            std::optional<std::u16string_view> expected, verified_region_file& file,
                                            refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
