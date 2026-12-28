#pragma once

#include "content_cell.hpp"
#include "map_root.hpp"
#include "map_tile_content.hpp"
#include "surface_storage_index.hpp"

#include "../store/document.hpp"

#include <cstdint>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <stdexcept>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

using tile_cell = content_cell<map_tile_content>;
using directory_cell = content_cell<decoded_directory_page>;

/// What a generation is, apart from the files it names. The numbers stand in the order of the root's lists.
struct map_picture {
    std::shared_ptr<const map_root> root;
    root_form form;
    /// SHA-256 of map.json as it was read. A changed page changes no digest of the root, only this one.
    std::string file_sha256;
    /// C#'s SnapshotId.
    std::string snapshot_id;
    surface_storage_index pages;
    std::vector<std::uint32_t> tiles;
    std::vector<std::uint32_t> directory;
    std::vector<std::uint32_t> patches;
};

/// One generation. It answers the same for as long as it is held, whatever happens to the map or its files.
class map_lease {
  public:
    [[nodiscard]] std::uint64_t generation() const noexcept { return blocks_->generation(); }
    [[nodiscard]] const map_picture& picture() const noexcept { return *picture_; }
    [[nodiscard]] const version& blocks() const noexcept { return *blocks_; }
    /// The cell of a tile or of a directory page that the map names, or null.
    [[nodiscard]] const tile_cell* tile(map_tile_coord coord) const;
    [[nodiscard]] const directory_cell* directory(std::size_t row) const;
    [[nodiscard]] const surface_patch* embedded_patch(std::size_t row) const;
    /// The checks of a whole document are C#'s until the map's own come. No game may open what was only read.
    [[nodiscard]] static constexpr bool checked() noexcept { return false; }

  private:
    friend class open_map;
    explicit map_lease(version_lease blocks);

    version_lease blocks_;
    const map_picture* picture_;
};

class open_map;
using open_map_result = std::variant<std::unique_ptr<open_map>, refusal>;
using map_lease_result = std::variant<map_lease, refusal>;

/// Gives each name of an open map one number, so no key of a map has to fit into a key of the store.
template <typename Key, typename Less> class name_numbers {
  public:
    [[nodiscard]] std::uint32_t of(const Key& key) {
        if (rows_.size() > std::numeric_limits<std::uint32_t>::max())
            throw std::length_error("an open map has no number left");
        return rows_.try_emplace(key, static_cast<std::uint32_t>(rows_.size())).first->second;
    }

  private:
    std::map<Key, std::uint32_t, Less> rows_;
};

/// An open map. One caller at a time may reload it. Any thread may take a lease.
class open_map {
  public:
    [[nodiscard]] static open_map_result from_folder(std::string_view directory) noexcept;
    [[nodiscard]] static open_map_result from_file(std::string_view path) noexcept;
    /// Opens a one-file map from its bytes, which are not kept.
    [[nodiscard]] static open_map_result from_memory(std::string_view bytes) noexcept;

    [[nodiscard]] map_lease lease() const { return map_lease(store_.lease_current()); }
    /// Reads the file again. The same bytes keep the generation, and a refusal keeps it too.
    [[nodiscard]] map_lease_result reload() noexcept;

  private:
    enum class origin : std::uint8_t { folder, file, memory };
    struct file_facts {
        std::shared_ptr<const map_root> root;
        root_form form;
        std::string sha256;
    };
    struct page_less {
        [[nodiscard]] bool operator()(const directory_page_ref& a, const directory_page_ref& b) const noexcept;
    };

    open_map(origin from, std::string_view path) : origin_(from), path_(path) {}

    [[nodiscard]] static open_map_result open(origin from, std::string_view location) noexcept;
    /// Without a root when the bytes still have the known hash.
    [[nodiscard]] file_facts read_file(std::string_view known) const;
    [[nodiscard]] static file_facts read_bytes(std::string_view bytes, root_form form, std::string_view directory);
    [[nodiscard]] map_lease show(const file_facts& file);
    void draft_tiles(const version& last, map_picture& next);
    void draft_directory(const version& last, map_picture& next);
    void draft_patches(map_picture& next);
    void remove_others(const version& last, block_key any, std::vector<std::uint32_t> kept);

    origin origin_;
    std::string path_;
    document store_;
    name_numbers<map_tile_coord, std::less<>> tiles_;
    name_numbers<directory_page_ref, page_less> directory_;
    name_numbers<surface_page_key, surface_detail::key_less> patches_;
};

} // namespace khaoz::worlddata::map
