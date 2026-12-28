#pragma once

#include "file_handle.hpp"
#include "folder_read.hpp"

namespace khaoz::worlddata::files {

enum class node_kind : std::uint8_t { regular, directory, link, other };

error path_error(operation step, io_reason reason = io_reason::unsafe_path) noexcept;
error system_failure(operation step, std::uint32_t code, io_reason missing = io_reason::file_missing) noexcept;
bool valid_name(std::u16string_view name) noexcept;
result<file_bytes> read_payload(const opened_file& file, read_limit limit) noexcept;

result<opened_file> open_directory(const std::filesystem::path& path);
result<opened_file> open_parent_directory(const opened_file& directory, const std::filesystem::path& spelling);
result<folder_identity> identify_directory(const opened_file& directory) noexcept;
result<std::filesystem::path> real_directory(const opened_file& directory, const std::filesystem::path& spelling);
bool same_path_component(const std::filesystem::path& left, const std::filesystem::path& right) noexcept;
std::filesystem::path absolute_path(const std::filesystem::path& path);
std::filesystem::path path_anchor(const std::filesystem::path& path);
bool same_directory_entry(const opened_file& parent, const std::filesystem::path& trusted_name,
                          const std::filesystem::path& candidate);
result<node_kind> inspect_child(const opened_file& directory, const std::filesystem::path& name);
result<opened_file> open_child_directory(const opened_file& directory, const std::filesystem::path& name);
result<opened_file> open_child_payload(const opened_file& directory, const std::filesystem::path& name);
result<std::filesystem::path> read_link(const opened_file& directory, const std::filesystem::path& name);

} // namespace khaoz::worlddata::files
