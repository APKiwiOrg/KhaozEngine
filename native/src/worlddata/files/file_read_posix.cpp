#include "file_handle.hpp"
#include "file_posix.hpp"

#include <algorithm>
#include <fcntl.h>
#include <limits>
#include <sys/stat.h>
#include <unistd.h>

namespace khaoz::worlddata::files {
namespace {

read_failure failed_read(int code, read_reason reason = read_reason::io) noexcept {
    if (code == EACCES || code == EPERM)
        reason = read_reason::access_denied;
    else if (code == ENOTDIR)
        reason = read_reason::directory_missing;
    else if (code == ENOMEM)
        reason = read_reason::out_of_memory;
    return {reason, static_cast<std::uint32_t>(code), {}, {}};
}

read_failure failed_open(const std::filesystem::path& path, int code) {
    if (code != ENOENT)
        return failed_read(code);
    const auto parent = path.has_parent_path() ? path.parent_path() : std::filesystem::path(".");
    struct stat facts{};
    if (retry_interrupted([&] { return stat(parent.c_str(), &facts); }) == 0)
        return failed_read(code, S_ISDIR(facts.st_mode) ? read_reason::file_missing : read_reason::directory_missing);
    if (errno == ENOENT || errno == ENOTDIR)
        return failed_read(code, read_reason::directory_missing);
    return failed_read(errno);
}

} // namespace

void close_file(std::intptr_t handle) noexcept {
    if (handle != file_handle_access::invalid)
        close(static_cast<int>(handle));
}

open_result open_read(const std::filesystem::path& path) {
    if (path.native().find('\0') != std::string::npos)
        return failed_read(EINVAL);
    const int descriptor = retry_interrupted([&] { return open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NONBLOCK); });
    if (descriptor == -1)
        return failed_open(path, errno);
    return file_handle_access::take(descriptor);
}

measure_result measure_file(const opened_file& file) noexcept {
    struct stat facts{};
    const auto descriptor = static_cast<int>(file_handle_access::get(file));
    if (retry_interrupted([&] { return fstat(descriptor, &facts); }) == -1)
        return failed_read(errno);
    if (S_ISDIR(facts.st_mode))
        return failed_read(EISDIR, read_reason::access_denied);
    if (!S_ISREG(facts.st_mode))
        return failed_read(0, read_reason::not_regular);
    if (facts.st_size < 0)
        return failed_read(EIO);
    return static_cast<std::uint64_t>(facts.st_size);
}

chunk_result read_chunk(const opened_file& file, std::span<std::byte> bytes, std::uint64_t offset) noexcept {
    const auto descriptor = static_cast<int>(file_handle_access::get(file));
    // macOS refuses to read more than INT_MAX bytes at once.
    const auto length = std::min(bytes.size(), static_cast<std::size_t>(std::numeric_limits<int>::max()));
    const auto count =
        retry_interrupted([&] { return pread(descriptor, bytes.data(), length, static_cast<off_t>(offset)); });
    if (count < 0)
        return failed_read(errno);
    return static_cast<std::size_t>(count);
}

} // namespace khaoz::worlddata::files
