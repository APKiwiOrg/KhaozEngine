#pragma once

#include "membership_coordinates.hpp"
#include "open_map.hpp"
#include "surface_page_lookup.hpp"
#include "surface_storage.hpp"

#include <map>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct patch_answer {
    surface_page_key key;
    surface_patch_status status;
    std::shared_ptr<const surface_patch> patch;
    /// The digest that the index names, also when the file could not be read. Empty without an entry.
    std::string semantic_sha256;
    std::optional<refusal> finding;
};

struct covered_slots {
    std::string surface_id;
    surface_slot_rect slots;
};

enum class find_status : std::uint8_t { complete, incomplete, capacity_exceeded };

/// MapPatchFindResult. Above a limit it holds the limit and nothing else.
struct found_patches {
    find_status status = find_status::complete;
    std::vector<patch_answer> patches;
    std::vector<covered_slots> known_empty;
    std::vector<patch_answer> unavailable;
    std::optional<refusal> capacity;
};

class surface_session;
using surface_session_result = std::variant<std::unique_ptr<surface_session>, refusal>;

/// One acquisition over one generation, C#'s IMapSurfaceAcquisitionSession, for one thread. A call that ran out of
/// memory ends it.
class surface_session {
  public:
    /// Copies what the scope refers to.
    [[nodiscard]] static surface_session_result open(map_lease lease, const space_scope& scope) noexcept;

    /// Finds the patches of the scope. Called once, before any read.
    [[nodiscard]] lattice_result<found_patches> find() noexcept;
    /// Reads one patch. A limit is a refusal here, as C# throws it.
    [[nodiscard]] lattice_result<patch_answer> read(patch_key_view key) noexcept;
    /// A surface of the map or null. The question counts as one check of metadata.
    [[nodiscard]] std::variant<const map_surface*, refusal> surface(std::string_view id) noexcept;
    /// The records whose shape touches a patch that this session gave, nothing where that is not known.
    [[nodiscard]] std::optional<std::span<const surface_incident_record>> incidents(patch_key_view key) const noexcept;
    /// Every patch that was asked for, in the order of the keys.
    [[nodiscard]] const std::set<surface_page_key, surface_detail::key_less>& reserved() const noexcept {
        return reserved_;
    }
    /// The pages that this session had to read from files.
    [[nodiscard]] std::int32_t pages_read() const noexcept { return pages_read_; }
    [[nodiscard]] const map_lease& lease() const noexcept { return lease_; }
    [[nodiscard]] const space_scope& scope() const noexcept { return scope_; }

  private:
    struct candidate {
        const surface_index_entry* entry;
        const patch_cell* cell;
    };
    using candidates = std::map<patch_key_view, candidate, surface_detail::key_less>;
    using record_rows = std::optional<std::span<const surface_incident_record>>;
    template <typename Content> using page_result = std::variant<std::shared_ptr<const Content>, surface_patch_status>;

    surface_session(map_lease lease, const space_scope& scope, std::shared_ptr<const resident_pages> resident);

    [[nodiscard]] const surface_storage_index& pages() const noexcept;
    [[nodiscard]] page_result<directory_content> directory(const directory_page_ref& page);
    [[nodiscard]] page_result<index_content> index(std::string_view surface, const directory_content& pages,
                                                   std::size_t row);
    void find_on(const map_surface& surface, const membership_rect& world, candidates& found, found_patches& result);
    [[nodiscard]] bool wanted(const surface_index_entry& entry, const map_surface& surface) const;
    void reserve(patch_key_view key);
    [[nodiscard]] patch_answer payload(const candidate& found);
    [[nodiscard]] patch_answer answer(patch_key_view key);

    map_lease lease_;
    /// The pages of a one-file map, which need no file.
    std::shared_ptr<const resident_pages> resident_;
    std::vector<surface_role> roles_;
    std::set<std::string, std::less<>> spaces_;
    space_scope scope_;
    surface_page_budget budget_;
    surface_folder_source files_;
    std::int32_t pages_read_ = 0;
    std::set<surface_page_key, surface_detail::key_less> reserved_;
    std::map<surface_page_key, record_rows, surface_detail::key_less> served_;
};

} // namespace khaoz::worlddata::map
