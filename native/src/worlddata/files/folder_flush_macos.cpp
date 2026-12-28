#include "file_posix.hpp"
#include "folder_write_posix.hpp"

#include <fcntl.h>
#include <unistd.h>

namespace khaoz::worlddata::files {

int flush_directory_barrier(int descriptor, durability guarantee) noexcept {
    if (guarantee == durability::local_power_loss)
        return retry_interrupted([&] { return fcntl(descriptor, F_FULLFSYNC, 0); });
    return retry_interrupted([&] { return fsync(descriptor); });
}

} // namespace khaoz::worlddata::files
