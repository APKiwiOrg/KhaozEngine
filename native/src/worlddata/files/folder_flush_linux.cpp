#include "file_posix.hpp"
#include "folder_write_posix.hpp"

#include <unistd.h>

namespace khaoz::worlddata::files {

int flush_file_barrier(int descriptor, durability) noexcept {
    return retry_interrupted([&] { return fsync(descriptor); });
}

int flush_directory_barrier(int descriptor, durability guarantee) noexcept {
    const auto synced = flush_file_barrier(descriptor, guarantee);
    return synced == -1 && linux_directory_sync_unsupported(errno) ? 0 : synced;
}

int flush_volume_barrier(int descriptor) noexcept {
    return retry_interrupted([&] { return syncfs(descriptor); });
}

} // namespace khaoz::worlddata::files
