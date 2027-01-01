#pragma once

#include "folder_answers.hpp"
#include "folder_names.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

class folder_squares;
class map_folder;

/// A file that a window was made from, with the hash that its map names for it.
struct read_file {
    folder_file file;
    /// Nothing for a page that the map does not have. The window has looked for it, so it changes when the page comes.
    std::optional<file_ref> content;

    bool operator==(const read_file&) const = default;
};

/// Every file but the start page. A digest of a square does not stand for its files, because it leaves out what no
/// path asks for.
struct read_files {
    /// The page on which a name stands follows from this number.
    std::int32_t id_buckets = 0;
    std::vector<read_file> files;
};

/// The files of all that these squares have read, and the pages of these names.
[[nodiscard]] read_files files_of(const map_folder& map, const folder_squares& squares,
                                  std::span<const std::string_view> names);

} // namespace khaoz::worlddata::map
