#include "folder_convert_files.hpp"

#include "folder_convert_rows.hpp"
#include "folder_refusal.hpp"
#include "map_tile_storage.hpp"

#include <algorithm>
#include <filesystem>
#include <new>
#include <system_error>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::conversion {
namespace {

std::string text_of(const std::filesystem::path& path) {
    const auto text = path.generic_u8string();
    return {text.begin(), text.end()};
}

} // namespace

void named_files::add(std::string path) {
    charge(budget_, 128 + path.capacity());
    paths_.insert(std::move(path));
}

void named_files::add(const root_tile& tile) {
    const auto path = map_tile_path({}, {tile.x, tile.z}, tile.hash);
    if (const auto* found = std::get_if<std::filesystem::path>(&path))
        add(text_of(*found));
}

void named_files::add(surface_file_kind kind, std::string_view sha256) {
    std::string path("tiles/surfaces/");
    path.append(1, static_cast<char>(kind)).append("/");
    if (kind == surface_file_kind::patch)
        path.append(sha256.substr(0, 2)).append("/");
    add(path.append(sha256).append(".json"));
}

void named_files::add(const foliage::pack& pack) {
    std::string path("tiles/foliage/r_");
    path.append(std::to_string(pack.region.x)).append("_").append(std::to_string(pack.region.z)).append("/");
    add(path.append(pack.sha256).append(".pack"));
}

std::optional<std::vector<std::string>> named_files::others(std::string_view folder) const {
    const std::filesystem::path root(std::u8string(folder.begin(), folder.end()));
    std::vector<std::string> found;
    std::error_code error;
    if (!std::filesystem::exists(root / "tiles", error))
        return error ? std::nullopt : std::optional(found);
    std::filesystem::recursive_directory_iterator at(root / "tiles", error);
    for (; !error && at != std::filesystem::recursive_directory_iterator(); at.increment(error)) {
        if (at->is_directory(error))
            continue;
        auto path = text_of(at->path().lexically_relative(root));
        if (paths_.contains(path))
            continue;
        charge(budget_, 3 * (sizeof(std::string) + path.capacity() + 1));
        found.push_back(std::move(path));
    }
    if (ran_out_of_memory(error))
        throw std::bad_alloc{};
    if (error)
        return std::nullopt;
    std::ranges::sort(found);
    return found;
}

} // namespace khaoz::worlddata::map::conversion
