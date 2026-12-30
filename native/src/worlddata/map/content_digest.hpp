#pragma once

#include "map_text.hpp"
#include "map_tile_findings.hpp"
#include "map_tile_hash.hpp"
#include "map_tile_storage.hpp"

#include "../common/sha256.hpp"

#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

class map_root;
struct root_tile;

/// An incremental projection of records into their ordered IDs and SHA-256 facts.
class map_content_digest {
  public:
    [[nodiscard]] std::optional<refusal> add(const map_tile_lists& lists) noexcept;
    [[nodiscard]] map_hash_result finish() const noexcept;

  private:
    using entries = std::map<std::string, digest256, ordinal_less>;
    struct record_names {
        std::string_view kind;
        std::string_view subject;
    };
    template <typename Row>
    void add_entities(const map_tile_lists& lists, const map_tile_rows<Row>& rows, record_names record, entries& into);

    struct tables {
        entries placements;
        entries spawns;
        entries players;
        std::map<map_tile_coord, digest256> sculpt;
    };

    // Made on the first use, because an empty std::map of MSVC takes memory and may fail.
    std::optional<tables> tables_;
    std::optional<refusal> failed_;
};

[[nodiscard]] map_hash_result hash_map_document_content(const map_root& root) noexcept;
using pinned_map_content_result = std::variant<std::string, map_tile_failure>;
[[nodiscard]] pinned_map_content_result hash_pinned_map_content(const map_root& root,
                                                                std::string_view directory) noexcept;
/// Reads the file of a tile, holds it against the hash that names it and gives it every check of a tile.
[[nodiscard]] map_tile_storage_result read_pinned_tile(const map_root& root, std::string_view directory,
                                                       const root_tile& entry) noexcept;

} // namespace khaoz::worlddata::map
