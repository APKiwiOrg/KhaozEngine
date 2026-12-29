#pragma once

#include "folder_read.hpp"

#include <sys/stat.h>

namespace khaoz::worlddata::files {

struct posix_node_identity {
    folder_identity id;
    mode_t mode;
};

constexpr folder_identity posix_identity(dev_t device, ino_t inode, timespec birth = {}) noexcept {
    constexpr std::uint64_t nanos_per_second = 1'000'000'000;
    return {static_cast<std::uint64_t>(device), static_cast<std::uint64_t>(inode),
            static_cast<std::uint64_t>(birth.tv_sec) * nanos_per_second + static_cast<std::uint64_t>(birth.tv_nsec)};
}

result<posix_node_identity> read_posix_identity(int parent, const char* name, operation step) noexcept;

} // namespace khaoz::worlddata::files
