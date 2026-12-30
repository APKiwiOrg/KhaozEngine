#pragma once

#include "map_tile_findings.hpp"
#include "open_map.hpp"
#include "resident_pages.hpp"
#include "surface_page_lookup.hpp"
#include "surface_storage.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

/// What one questioner may read, and how many pages it did read from files.
struct page_account {
    /// Null for a walk through everything.
    surface_page_budget* budget = nullptr;
    std::int32_t read = 0;
};

template <typename Content> using page_answer = std::variant<std::shared_ptr<const Content>, surface_patch_status>;
using patch_payload = std::variant<patch_content_cell::content, surface_storage_failure>;
/// Null for a place without a tile.
using generation_byte_count = std::variant<std::uint64_t, surface_storage_failure>;
using tile_payload = std::variant<tile_cell::content, map_tile_failure>;

/// The pages, patches and tiles of one generation. The first question reads a file, and its content hangs in the cell
/// of its name for everybody else. A failure is not kept. A lack of memory is thrown, and so is a budget at its end.
class generation_files {
  public:
    [[nodiscard]] static std::variant<generation_files, refusal> open(map_lease lease) noexcept;

    [[nodiscard]] const map_lease& lease() const noexcept { return lease_; }
    [[nodiscard]] const surface_storage_index& index() const noexcept;
    /// A directory page by its place in the index.
    [[nodiscard]] page_answer<directory_content> directory(std::size_t row, page_account& account) const;
    /// An index page by its place in the directory page.
    [[nodiscard]] page_answer<index_content> page(std::string_view surface, const directory_content& directory,
                                                  std::size_t row, page_account& account) const;
    /// The patch of an entry, held against everything that the index says about it.
    [[nodiscard]] patch_payload patch(const surface_index_entry& entry, const patch_content_cell& cell) const;
    /// A tile whose content has the hash of its name and passed every check of a tile.
    [[nodiscard]] tile_payload tile(map_tile_coord coord) const;
    [[nodiscard]] generation_byte_count tile_bytes(map_tile_coord coord) const noexcept;
    [[nodiscard]] generation_byte_count page_bytes(surface_file_kind kind, std::string_view digest) const noexcept;
    /// The length of the file that a patch read opens. Zero for a one-file map and for a length no read accepts.
    [[nodiscard]] std::uint64_t patch_file_bytes(std::string_view digest) const;

  private:
    generation_files(map_lease lease, std::shared_ptr<const resident_pages> resident);

    map_lease lease_;
    /// The pages of a one-file map, which need no file.
    std::shared_ptr<const resident_pages> resident_;
    surface_folder_source files_;
};

} // namespace khaoz::worlddata::map
