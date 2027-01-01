#pragma once

#include "map_random_edits.hpp"
#include "worlddata/map/folder_pages.hpp"

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <utility>

namespace map_random {

using digest_square = std::pair<std::int32_t, std::int32_t>;

struct digest_snapshot {
    std::map<std::string, digest_square, std::less<>> homes;
    std::map<digest_square, decltype(khaoz::worlddata::map::square_entry::digests)> squares;
    std::string settings;
};

struct digest_failure {
    std::optional<digest_square> home;
    std::string detail;
};

std::string edit_subject_key(std::string_view kind, std::string_view id);
std::optional<digest_failure> check_edit_digests(const map_edit& edit, const digest_snapshot& before,
                                                 const digest_snapshot& after);

} // namespace map_random
