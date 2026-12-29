#pragma once

#include "folder_write_os.hpp"

#include <cerrno>

namespace khaoz::worlddata::files {

constexpr bool mac_full_sync_unsupported(int code) noexcept { return code == ENOTSUP || code == EINVAL; }
constexpr bool linux_directory_sync_unsupported(int code) noexcept { return code == EINVAL; }

result<lease_file> make_flock_lease(opened_file file, int code) noexcept;
result<std::optional<entry_kind>> visit_kind(const result<node_kind>& inspected) noexcept;
int flush_file_barrier(int descriptor, durability guarantee) noexcept;
int flush_directory_barrier(int descriptor, durability guarantee) noexcept;
int flush_volume_barrier(int descriptor) noexcept;

using barrier = std::function<outcome(const opened_file&, durability)>;

struct parent_barriers {
    barrier directory;
    barrier volume;
};

outcome flush_parent_directories(const opened_file& world, const std::filesystem::path& spelling, std::uint64_t volume,
                                 durability guarantee, const parent_barriers& barriers);

} // namespace khaoz::worlddata::files
