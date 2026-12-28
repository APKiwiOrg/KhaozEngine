#pragma once

#include "folder_write_os.hpp"

#include <cerrno>

namespace khaoz::worlddata::files {

constexpr bool mac_full_sync_unsupported(int code) noexcept { return code == ENOTSUP || code == EINVAL; }
constexpr bool linux_directory_sync_unsupported(int code) noexcept { return code == EINVAL; }

result<bool> flock_exclusivity(int code) noexcept;
result<std::optional<entry_kind>> visit_kind(const result<node_kind>& inspected) noexcept;
int flush_file_barrier(int descriptor, durability guarantee) noexcept;
int flush_directory_barrier(int descriptor, durability guarantee) noexcept;

} // namespace khaoz::worlddata::files
