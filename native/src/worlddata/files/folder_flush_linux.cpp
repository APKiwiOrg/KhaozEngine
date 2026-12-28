#include "file_posix.hpp"
#include "folder_write_posix.hpp"

#include <unistd.h>

namespace khaoz::worlddata::files {

int flush_directory_barrier(int descriptor, durability) noexcept {
    return retry_interrupted([&] { return fsync(descriptor); });
}

} // namespace khaoz::worlddata::files
