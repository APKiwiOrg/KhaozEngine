#include "folder_names.hpp"

#include "folder_numbers.hpp"

#include <limits>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

std::string placed(std::string_view start, square_place place) {
    return std::string(start).append(std::to_string(place.x)).append("_").append(std::to_string(place.z));
}

std::optional<std::string> region_path(const folder_file& file, std::string_view end) {
    if (!region_in_range(file.place))
        return std::nullopt;
    return placed("pages/r_", file.place).append(end);
}

std::optional<std::string> square_path(const folder_file& file, std::string_view end) {
    if (!square_in_range(file.place))
        return std::nullopt;
    return placed("pieces/s_", file.place).append(end);
}

std::optional<std::string> numbered_path(std::string_view start, std::int64_t n, std::int64_t last) {
    if (n < 0 || n > last)
        return std::nullopt;
    return std::string(start).append(std::to_string(n)).append(".jsonl");
}

} // namespace

std::uint64_t folder_limit(folder_kind kind) noexcept {
    constexpr std::uint64_t mebibyte = 1U << 20U;
    switch (kind) {
    case folder_kind::ground:
    case folder_kind::plants:
        return 32 * mebibyte;
    case folder_kind::things:
        return 8 * mebibyte;
    case folder_kind::region:
        return mebibyte;
    case folder_kind::ids:
    case folder_kind::numbers:
        return 4 * mebibyte;
    case folder_kind::settings:
    case folder_kind::world:
    case folder_kind::models:
    case folder_kind::reach:
    case folder_kind::places:
    case folder_kind::region_numbers:
        break;
    }
    return 16 * mebibyte;
}

std::optional<std::string> folder_path(const folder_file& file) {
    switch (file.kind) {
    case folder_kind::settings:
        return "map.json";
    case folder_kind::world:
        return "world.jsonl";
    case folder_kind::models:
        return "pages/models.jsonl";
    case folder_kind::things:
        return square_path(file, ".things.jsonl");
    case folder_kind::ground:
        return square_path(file, ".ground.jsonl");
    case folder_kind::plants:
        if (!region_in_range(file.place) || file.n < 1 || file.n > 65535)
            return std::nullopt;
        return placed("pieces/r_", file.place).append(".p").append(std::to_string(file.n)).append(".plants.jsonl");
    case folder_kind::region:
        return region_path(file, ".region.jsonl");
    case folder_kind::reach:
        return region_path(file, ".reach.jsonl");
    case folder_kind::places:
        return region_path(file, ".places.jsonl");
    case folder_kind::region_numbers:
        return region_path(file, ".numbers.jsonl");
    case folder_kind::ids:
        return numbered_path("pages/ids_", file.n, std::numeric_limits<std::int32_t>::max());
    case folder_kind::numbers:
        return numbered_path("pages/numbers_", file.n, last_number_page);
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
