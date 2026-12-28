#pragma once

#include "file_read.hpp"

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::files {

enum class io_reason : std::uint8_t {
    file_missing,
    directory_missing,
    access_denied,
    sharing_violation,
    lock_busy,
    unsafe_path,
    not_regular,
    read_changed,
    limit_exceeded,
    already_exists,
    disk_full,
    io,
    out_of_memory,
    invalid_state
};

enum class operation : std::uint8_t {
    open_folder,
    open_file,
    measure,
    read,
    list,
    lock,
    create_folder,
    create_file,
    write,
    flush_file,
    flush_folder,
    close,
    rename,
    remove
};

struct error {
    io_reason reason;
    operation step;
    std::uint32_t system_error;
    std::optional<std::uint64_t> limit;
    std::optional<std::uint64_t> actual;
};

template <typename T> using result = std::variant<T, error>;
using outcome = result<std::monostate>;

struct folder_identity {
    std::uint64_t volume;
    std::uint64_t file_id_low;
    std::uint64_t file_id_high;
    bool operator==(const folder_identity&) const = default;
};

struct read_limit {
    std::uint64_t max_bytes;
};

struct file_bytes {
    std::vector<std::byte> bytes;
};

class entry_name {
  public:
    static result<entry_name> parse(std::u16string_view component);
    std::u16string_view text() const noexcept;

  private:
    entry_name() = default;
    std::u16string text_;
};

class read_folder {
  public:
    static result<read_folder> open(const std::filesystem::path& caller_path);
    read_folder(read_folder&&) noexcept;
    read_folder& operator=(read_folder&&) noexcept;
    ~read_folder();

    folder_identity identity() const noexcept;
    result<file_bytes> read(std::span<const entry_name> relative, read_limit limit) const;

  private:
    struct state;
    explicit read_folder(std::unique_ptr<state> state) noexcept;
    std::unique_ptr<state> state_;
};

result<std::filesystem::path> resolve_content_path(const std::filesystem::path& root,
                                                   const std::filesystem::path& directory,
                                                   std::u16string_view reference);

} // namespace khaoz::worlddata::files
