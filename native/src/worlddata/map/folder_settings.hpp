#pragma once

#include "canonical_text.hpp"
#include "folder_answers.hpp"
#include "folder_budget.hpp"
#include "folder_source.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr float folder_default_tile_size = 16.0F;

/// A plant layer as map.json describes it.
struct settings_layer {
    std::int32_t number;
    /// The exact bytes of the quoted id and of the whole row.
    std::string_view id;
    std::string_view row;
    /// Where the raster starts, which says in which square each chunk stands.
    float origin_x;
    float origin_z;
    float cell_size;
};

/// map.json of a map folder. Everything that is needed once for the whole map stands here.
class folder_settings {
  public:
    /// Throws folder_refused for bytes of another form. The bytes of the file are charged already. The budget keeps the
    /// charge for at least retained_bytes.
    folder_settings(const folder_bytes& file, std::string_view map_id, folder_budget& budget);

    [[nodiscard]] const canonical_object& members() const noexcept { return members_; }
    /// The rows of the floors that are not in a square.
    [[nodiscard]] const std::vector<std::string_view>& surfaces() const noexcept { return surfaces_; }
    [[nodiscard]] const std::vector<settings_layer>& layers() const noexcept { return layers_; }
    [[nodiscard]] float tile_size() const noexcept { return tile_size_; }
    /// The highest of the old numbers. Numbers of squares start far above it.
    [[nodiscard]] std::int64_t old_mark() const noexcept { return old_mark_; }

    [[nodiscard]] std::string_view digest() const noexcept { return digest_; }
    /// What paths read from the settings, apart from floors and media.
    [[nodiscard]] std::string_view walk_digest() const noexcept { return walk_digest_; }
    /// By the exact bytes of the quoted id. Nothing for a floor that stands in a square.
    [[nodiscard]] const digest256* surface_digest(std::string_view id) const noexcept;
    [[nodiscard]] const digest256* medium_digest(std::string_view key) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;

  private:
    /// The digests of one kind in the order of the exact bytes of their names.
    struct named_digest {
        std::string_view name;
        digest256 digest;
    };
    using digests = std::vector<named_digest>;

    static const digest256* find(const digests& rows, std::string_view name) noexcept;
    static void finish(digests& rows);
    void read_members(std::string_view map_id, folder_budget& budget);
    void read_layers(std::string_view foliage, folder_budget& budget);
    void read_settings_owners(std::string_view owner_rows, std::span<const std::string_view> floors,
                              folder_budget& budget) const;
    void read_media(std::string_view water, folder_budget& budget);

    // Every view points into this line, which stays in its place when the settings move.
    std::unique_ptr<const std::string> line_;
    canonical_object members_;
    std::vector<std::string_view> surfaces_;
    std::vector<settings_layer> layers_;
    std::int64_t old_mark_ = 0;
    float tile_size_ = folder_default_tile_size;
    std::string digest_;
    std::string walk_digest_;
    digests surface_digests_;
    digests medium_digests_;
};

/// The form in which map.json stands in the folder: two spaces for each level, one member on each line.
[[nodiscard]] std::string indented_form(std::string_view line);
/// Refuses an oversized settings file and charges its complete text before it allocates.
[[nodiscard]] std::string indented_form(std::string_view line, folder_budget& budget);

} // namespace khaoz::worlddata::map
