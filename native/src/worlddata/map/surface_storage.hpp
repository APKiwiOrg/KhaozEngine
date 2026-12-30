#pragma once

#include "refusal.hpp"

#include <cstddef>
#include <filesystem>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_surface_page_bytes = 1'048'576;
inline constexpr std::int32_t max_surface_page_entries = 256;

enum class surface_file_kind : char { patch = 'p', index = 'i', directory = 'd' };
enum class surface_patch_status : std::uint8_t { present, known_empty, unloaded, missing, corrupt };

struct surface_storage_failure {
    surface_patch_status status;
    std::optional<refusal> detail;
};

using surface_file_read = std::variant<std::vector<std::byte>, surface_storage_failure>;

class surface_file_source {
  public:
    virtual ~surface_file_source() = default;
    [[nodiscard]] surface_file_read read(surface_file_kind kind, std::string_view digest) const noexcept;

  private:
    [[nodiscard]] virtual surface_file_read read_verified_name(surface_file_kind kind, std::string_view name) const = 0;
};

class surface_folder_source final : public surface_file_source {
  public:
    explicit surface_folder_source(std::string_view root) noexcept;

  private:
    [[nodiscard]] surface_file_read read_verified_name(surface_file_kind kind, std::string_view name) const override;

    std::filesystem::path root_;
    bool root_out_of_memory_ = false;
};

struct surface_memory_file {
    surface_file_kind kind;
    std::string_view digest;
    std::span<const std::byte> bytes;
    std::optional<std::int64_t> snapshot_length;
};

/// The caller owns the files and their bytes for as long as the source lives.
class surface_memory_source final : public surface_file_source {
  public:
    explicit surface_memory_source(std::span<const surface_memory_file> files) noexcept : files_(files) {}

  private:
    [[nodiscard]] surface_file_read read_verified_name(surface_file_kind kind, std::string_view name) const override;

    std::span<const surface_memory_file> files_;
};

[[nodiscard]] std::optional<refusal> validate_surface_digest(std::string_view digest) noexcept;

/// Reads a regular tile file within its byte budget. The tile codec checks the digest after parsing.
[[nodiscard]] surface_file_read read_tile_snapshot(const std::filesystem::path& path, std::string_view digest,
                                                   std::size_t max_bytes) noexcept;
/// Reads map.json or a one-file map within the byte budget of a root.
[[nodiscard]] surface_file_read read_root_snapshot(const std::filesystem::path& path, std::size_t max_bytes) noexcept;

} // namespace khaoz::worlddata::map
