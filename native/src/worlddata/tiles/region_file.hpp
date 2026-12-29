#pragma once

#include "file_admission.hpp"
#include "read_types.hpp"

namespace khaoz::worlddata::tiles {

struct verified_region_file {
    std::vector<std::byte> bytes;
    std::string source;
    bool staged = false;
};

enum class region_file_name : std::uint8_t { normal, staged };

template <class Read>
[[nodiscard]] khaoz_status select_region_file(bool has_stage, verified_region_file& file, refusal_detail& refusal,
                                              Read read) {
    const auto first = read(region_file_name::normal, file, refusal);
    if (first != KHAOZ_ERROR_INVALID_ARGUMENT || !has_stage)
        return first;

    refusal_detail retry;
    const auto stage = read(region_file_name::staged, file, retry);
    if (stage == KHAOZ_OK) {
        file.staged = true;
        return KHAOZ_OK;
    }
    if (stage == KHAOZ_ERROR_OUT_OF_MEMORY)
        return stage;
    retry = {};
    const auto last = read(region_file_name::normal, file, retry);
    return last == KHAOZ_OK || last == KHAOZ_ERROR_OUT_OF_MEMORY ? last : first;
}

[[nodiscard]] khaoz_status read_region_file(std::u16string_view directory, region_coord key,
                                            std::optional<std::u16string_view> expected, verified_region_file& file,
                                            refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
