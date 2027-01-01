#pragma once

#include "content_cell.hpp"
#include "ground_surface.hpp"
#include "map_root.hpp"
#include "map_tile_content.hpp"
#include "surface_storage_index.hpp"

#include "../store/document.hpp"

#include <cstdint>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

using tile_cell = content_cell<map_tile_content>;
using patch_content_cell = content_cell<surface_patch>;

/// An index page with one cell for the patch of each entry.
struct index_content {
    explicit index_content(decoded_index_page page)
        : entries(std::move(page)), patches(std::make_unique<patch_content_cell[]>(entries.size())) {}

    decoded_index_page entries;
    std::unique_ptr<patch_content_cell[]> patches;
};
using index_cell = content_cell<index_content>;

/// A directory page with one cell for each index page it names.
struct directory_content {
    explicit directory_content(decoded_directory_page page) : pages(std::move(page)), indexes(pages.size()) {
        for (auto& index : indexes)
            index = std::make_unique<index_cell>(cell_memory::always);
    }

    decoded_directory_page pages;
    std::vector<std::unique_ptr<index_cell>> indexes;
};
using directory_cell = content_cell<directory_content>;

/// One surface of the root as every question takes it.
struct map_surface {
    ground_surface ground;
    const root_surface* row;
};

/// The surface that a row describes. The row has a name, a frame and known enums, and it outlives the answer.
[[nodiscard]] map_surface map_surface_of(const root_surface& row);

struct resident_pages;

/// What a generation is, apart from the files it names. The numbers stand in the order of the root's lists.
struct map_picture {
    std::shared_ptr<const map_root> root;
    root_form form;
    /// SHA-256 of map.json as it was read. A changed page changes no digest of the root, only this one.
    std::string file_sha256;
    /// C#'s SnapshotId.
    std::string snapshot_id;
    /// The folder of the files, empty for a one-file map.
    std::string folder;
    /// In the ordinal order of their names.
    std::vector<map_surface> surfaces;
    surface_storage_index pages;
    /// The index that a one-file map does not carry, made for the first question. Null for a tiled map.
    std::shared_ptr<const content_cell<resident_pages>> resident;
    std::vector<std::uint32_t> tiles;
    std::vector<std::uint32_t> directory;
    std::vector<std::uint32_t> patches;
};

/// One generation. It answers the same for as long as it is held, whatever happens to the map or its files.
class map_lease {
  public:
    /// Another lease on the generation of this one.
    [[nodiscard]] static map_lease of(std::shared_ptr<const map_lease> held);
    [[nodiscard]] std::uint64_t generation() const noexcept { return blocks_->generation(); }
    [[nodiscard]] const map_picture& picture() const noexcept { return *picture_; }
    [[nodiscard]] const version& blocks() const noexcept { return *blocks_; }
    /// The place of a tile in the list of the root.
    [[nodiscard]] std::optional<std::size_t> tile_row(map_tile_coord coord) const noexcept;
    [[nodiscard]] const tile_cell* tile(std::size_t row) const;
    /// The cell of a tile that the map names, or null.
    [[nodiscard]] const tile_cell* tile(map_tile_coord coord) const;
    [[nodiscard]] const directory_cell* directory(std::size_t row) const;
    [[nodiscard]] const surface_patch* embedded_patch(std::size_t row) const;
    [[nodiscard]] const map_surface* surface(std::string_view id) const noexcept;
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

/// Told before each read of the map's file.
struct map_file_observer {
    void* context = nullptr;
    void (*reading)(void*) = nullptr;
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
    /// Whether the file holds other bytes than the lease was read from. A question for the moment when a file that
    /// the map names is missing or damaged, because a save may just have replaced it.
    [[nodiscard]] std::variant<bool, refusal> changed(const map_lease& since) const noexcept;
    /// Only while no other thread uses the map.
    void observe_file(map_file_observer observer) noexcept { observer_ = observer; }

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
    [[nodiscard]] static std::unique_ptr<open_map> first_shown(origin from, std::string_view location);
    template <typename Result, typename Ask> [[nodiscard]] static Result guarded(origin from, Ask ask) noexcept;
    /// Hands over the bytes of the file, and names the file in every refusal.
    template <typename Use> [[nodiscard]] auto with_file(Use use) const;
    /// Without a root when the bytes still have the known hash.
    [[nodiscard]] file_facts read_file(std::string_view known) const;
    [[nodiscard]] static file_facts read_bytes(std::string_view bytes, const root_options& options,
                                               std::string_view source_path = {});
    [[nodiscard]] map_lease show(const file_facts& file);
    void draft_tiles(const version& last, map_picture& next);
    void draft_directory(const version& last, map_picture& next);
    void draft_patches(map_picture& next);
    void remove_others(const version& last, block_key any, std::vector<std::uint32_t> kept);

    origin origin_;
    std::string path_;
    map_file_observer observer_;
    document store_;
    name_numbers<map_tile_coord, std::less<>> tiles_;
    name_numbers<directory_page_ref, page_less> directory_;
    name_numbers<surface_page_key, surface_detail::key_less> patches_;
};

} // namespace khaoz::worlddata::map
