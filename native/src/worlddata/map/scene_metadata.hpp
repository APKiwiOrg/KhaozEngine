#pragma once

#include "generation_files.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::worlddata::map {

struct scene_scan_limits {
    std::int32_t tiles = 65'536;
    std::int32_t metadata_rows = 65'536;
    std::int32_t memberships = 262'144;
    std::int32_t memberships_per_resource = 4096;
    std::int64_t scanned_bytes = 134'217'728;
    std::int64_t metadata_bytes = 67'108'864;
};

struct scene_scan_work {
    std::int64_t tile_reads = 0;
    std::int64_t metadata_rows = 0;
    std::int64_t memberships = 0;
    std::int64_t scanned_bytes = 0;
    std::int64_t retained_bytes = 0;
    /// The index of the roof names. It is counted, and no limit refuses it.
    std::int64_t roof_name_bytes = 0;
    /// What is kept of the footprints of buildings that end at ground of the map, counted in the same way. C# keeps
    /// nothing of them.
    std::int64_t footprint_bytes = 0;
};

/// Pays for what a capture keeps, before it grows.
class scene_scan_payer {
  public:
    scene_scan_payer() = default;
    scene_scan_payer(const scene_scan_payer&) = delete;
    scene_scan_payer& operator=(const scene_scan_payer&) = delete;

    /// False when there is no room. A thing has a row in the tables of the capture.
    virtual bool pay(std::uint64_t bytes, bool is_thing) noexcept = 0;

  protected:
    ~scene_scan_payer() = default;
};

class scene_scan {
  public:
    /// The payer outlives this.
    explicit scene_scan(scene_scan_limits limits = {}, scene_scan_payer* payer = nullptr) noexcept
        : limits_(limits), payer_(payer) {}

    [[nodiscard]] std::optional<refusal> admit_tiles(std::uint64_t count) const noexcept;
    [[nodiscard]] std::optional<refusal> scan(std::uint64_t bytes) noexcept;
    [[nodiscard]] std::optional<refusal> scratch(std::uint64_t bytes) const noexcept;
    [[nodiscard]] std::optional<refusal> reserve_working_bytes(std::uint64_t bytes) noexcept;
    void release_working_bytes(std::uint64_t bytes) noexcept { working_bytes_ -= bytes; }
    [[nodiscard]] std::optional<refusal> retain_bytes(std::uint64_t bytes) noexcept;
    [[nodiscard]] std::optional<refusal> retain(std::uint64_t bytes, std::uint64_t memberships = 1) noexcept;
    void read_tile() noexcept { ++work_.tile_reads; }
    void count_roof_name(std::string_view name) noexcept;
    void count_footprint(std::uint64_t bytes) noexcept { work_.footprint_bytes += static_cast<std::int64_t>(bytes); }
    [[nodiscard]] const scene_scan_limits& limits() const noexcept { return limits_; }
    [[nodiscard]] scene_scan_work work(bool accepted) const noexcept;

  private:
    [[nodiscard]] std::optional<refusal> keep(std::uint64_t bytes, bool is_thing) noexcept;

    scene_scan_limits limits_;
    scene_scan_payer* payer_;
    scene_scan_work work_;
    std::uint64_t working_bytes_ = 0;
};

enum class scene_metadata_status : std::uint8_t { incomplete, missing, corrupt, capacity_exceeded, out_of_memory };

struct scene_metadata_failure {
    scene_metadata_status status;
    std::optional<refusal> detail;
};

/// Owns the index pages behind the ordered entries.
class scene_surface_metadata {
  public:
    scene_surface_metadata(std::vector<std::shared_ptr<const index_content>> pages,
                           std::vector<const surface_index_entry*> entries) noexcept
        : pages_(std::move(pages)), entries_(std::move(entries)) {}

    [[nodiscard]] std::span<const surface_index_entry* const> entries() const noexcept { return entries_; }

  private:
    std::vector<std::shared_ptr<const index_content>> pages_;
    std::vector<const surface_index_entry*> entries_;
};

using scene_surfaces_result = std::variant<scene_surface_metadata, scene_metadata_failure>;
using scene_tile_result = std::variant<tile_cell::content, scene_metadata_failure>;

[[nodiscard]] scene_surfaces_result read_scene_surfaces(const generation_files& files, scene_scan& scan) noexcept;
[[nodiscard]] scene_tile_result read_scene_tile(const generation_files& files, map_tile_coord coord,
                                                scene_scan& scan) noexcept;
[[nodiscard]] scene_tile_result read_scene_resident_tile(tile_cell::content tile, bool loaded,
                                                         scene_scan& scan) noexcept;

} // namespace khaoz::worlddata::map
