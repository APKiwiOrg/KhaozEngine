#pragma once

#include "folder_write_os.hpp"

namespace khaoz::worlddata::files {

result<bool> flock_exclusivity(int code) noexcept;
int flush_directory_barrier(int descriptor, durability guarantee) noexcept;

} // namespace khaoz::worlddata::files
