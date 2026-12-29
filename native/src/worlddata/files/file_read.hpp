#pragma once

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <optional>
#include <variant>
#include <vector>

namespace khaoz::worlddata::files {

enum class read_reason : std::uint8_t {
    file_missing,
    directory_missing, // Includes ENOTDIR and ERROR_PATH_NOT_FOUND.
    not_regular,
    too_large,
    changed,
    access_denied,
    sharing_violation,
    io,
    out_of_memory
};

struct read_failure {
    read_reason reason;
    std::uint32_t system_error;
    // Too large carries limit and size. Changed carries initial size and bytes read, at most initial size plus one.
    std::optional<std::uint64_t> expected_bytes;
    std::optional<std::uint64_t> actual_bytes;
};

using read_result = std::variant<std::vector<std::byte>, read_failure>;

class opened_file {
  public:
    opened_file(opened_file&&) noexcept;
    opened_file& operator=(opened_file&&) noexcept;
    ~opened_file();

  private:
    friend struct file_handle_access;
    explicit opened_file(std::intptr_t handle) noexcept;
    std::intptr_t handle_;
};

/// Reads an already-open regular-file candidate from offset zero, with one reader per handle.
[[nodiscard]] read_result read_file(const opened_file& file, std::uint64_t max_bytes) noexcept;

/// Opens the caller's finished path, follows links, and reads the opened file.
[[nodiscard]] read_result read_file(const std::filesystem::path& path, std::uint64_t max_bytes) noexcept;

} // namespace khaoz::worlddata::files
