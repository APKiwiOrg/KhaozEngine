#include "file_posix.hpp"
#include "folder_write_posix.hpp"

#include <fcntl.h>
#include <unistd.h>

namespace khaoz::worlddata::files {

int flush_file_barrier(int descriptor, durability guarantee) noexcept {
    if (guarantee == durability::local_power_loss) {
        const auto synced = retry_interrupted([&] { return fcntl(descriptor, F_FULLFSYNC, 0); });
        if (synced != -1 || !mac_full_sync_unsupported(errno))
            return synced;
    }
    return retry_interrupted([&] { return fsync(descriptor); });
}

int flush_directory_barrier(int descriptor, durability guarantee) noexcept {
    return flush_file_barrier(descriptor, guarantee);
}

int flush_volume_barrier(int descriptor) noexcept {
    return retry_interrupted([&] { return fsync_volume_np(descriptor, SYNC_VOLUME_WAIT | SYNC_VOLUME_FULLSYNC); });
}

} // namespace khaoz::worlddata::files
