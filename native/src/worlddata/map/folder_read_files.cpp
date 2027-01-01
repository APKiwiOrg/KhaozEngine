#include "folder_read_files.hpp"

#include "folder_squares.hpp"
#include "map_folder.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

template <typename Rows, typename Number>
std::optional<file_ref> content_of(const Rows& rows, std::int64_t n, const Number& number) {
    const auto at = std::ranges::find(rows, n, number);
    return at != rows.end() ? std::optional(at->file) : std::nullopt;
}

} // namespace

read_files files_of(const map_folder& map, const folder_squares& squares, std::span<const std::string_view> names) {
    const auto& start = map.start();
    read_files read{start.id_buckets, {{{folder_kind::settings}, start.settings}}};
    const auto add = [&](const folder_file& file, const std::optional<file_ref>& content) {
        if (content)
            read.files.push_back({file, content});
    };
    add({folder_kind::models}, start.models);
    for (const auto& region : squares.regions()) {
        const auto* entry = start.region(region->place);
        if (entry == nullptr)
            continue;
        add({folder_kind::region, region->place}, entry->region);
        // A page that is not there yet counts too, because the first thing that reaches in from outside makes it.
        if (region->reach_read)
            read.files.push_back({{folder_kind::reach, region->place}, entry->reach});
        for (const auto& plants : region->plants)
            add({folder_kind::plants, region->place, plants.layer},
                content_of(region->page->plants, plants.layer, &numbered_file::n));
    }
    for (const auto& square : squares.all()) {
        const auto* region = squares.region(region_of(square->place));
        const auto* entry = region != nullptr && region->page ? region->page->square(square->place) : nullptr;
        if (entry == nullptr)
            continue;
        add({folder_kind::things, square->place}, entry->things);
        add({folder_kind::ground, square->place}, entry->ground);
    }
    std::vector<std::int32_t> pages;
    for (const auto name : names) {
        const auto some = id_buckets_of(name, start.id_buckets);
        pages.insert(pages.end(), some.begin(), some.end());
    }
    std::ranges::sort(pages);
    const auto twice = std::ranges::unique(pages);
    pages.erase(twice.begin(), twice.end());
    for (const auto n : pages)
        read.files.push_back({{folder_kind::ids, {}, n}, content_of(start.ids, n, &numbered_file::n)});
    return read;
}

} // namespace khaoz::worlddata::map
