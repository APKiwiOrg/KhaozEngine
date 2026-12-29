#include "file_posix.hpp"
#include "folder_os.hpp"

#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>

namespace khaoz::worlddata::files {
namespace {

#ifdef __APPLE__
constexpr int search_only = O_SEARCH;
#else
constexpr int search_only = O_PATH;
#endif
constexpr auto directory_flags = static_cast<unsigned>(search_only) | static_cast<unsigned>(O_DIRECTORY | O_CLOEXEC);

int descriptor_of(const opened_file& file) noexcept { return static_cast<int>(file_handle_access::get(file)); }

} // namespace

error system_failure(operation step, std::uint32_t code, io_reason missing) noexcept {
    auto reason = io_reason::io;
    switch (code) {
    case ENOENT:
        reason = missing;
        break;
    case ENOTDIR:
        reason = io_reason::directory_missing;
        break;
    case EACCES:
    case EPERM:
    case EROFS:
        reason = io_reason::access_denied;
        break;
    case ELOOP:
        reason = io_reason::unsafe_path;
        break;
    case EEXIST:
        reason = io_reason::already_exists;
        break;
    case EDQUOT:
    case ENOSPC:
        reason = io_reason::disk_full;
        break;
    case ENOMEM:
        reason = io_reason::out_of_memory;
        break;
    default:
        break;
    }
    return {reason, step, code, {}, {}};
}

result<opened_file> open_directory(const std::filesystem::path& path) {
    if (path.native().find('\0') != std::string::npos)
        return path_error(operation::open_folder);
    const int descriptor = retry_interrupted([&] { return open(path.c_str(), static_cast<int>(directory_flags)); });
    if (descriptor == -1)
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(errno), io_reason::directory_missing);
    return file_handle_access::take(descriptor);
}

result<opened_file> open_parent_directory(const opened_file& directory, const std::filesystem::path&) {
    return open_child_directory(directory, "..");
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Path component equality is symmetric.
bool same_path_component(const std::filesystem::path& left, const std::filesystem::path& right) noexcept {
    return left == right;
}

std::filesystem::path absolute_path(const std::filesystem::path& path) { return std::filesystem::absolute(path); }

std::filesystem::path path_anchor(const std::filesystem::path& path) { return path.root_path(); }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The two names are compared without following either one.
bool same_directory_entry(const opened_file& parent, const std::filesystem::path& trusted_name,
                          const std::filesystem::path& candidate) {
    const auto descriptor = descriptor_of(parent);
    struct stat trusted_facts{};
    struct stat candidate_facts{};
    return retry_interrupted(
               [&] { return fstatat(descriptor, trusted_name.c_str(), &trusted_facts, AT_SYMLINK_NOFOLLOW); }) == 0 &&
           retry_interrupted(
               [&] { return fstatat(descriptor, candidate.c_str(), &candidate_facts, AT_SYMLINK_NOFOLLOW); }) == 0 &&
           trusted_facts.st_dev == candidate_facts.st_dev && trusted_facts.st_ino == candidate_facts.st_ino;
}

result<folder_identity> identify_directory(const opened_file& directory) noexcept {
    struct stat facts{};
    if (retry_interrupted([&] { return fstat(descriptor_of(directory), &facts); }) == -1)
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(errno));
    return folder_identity{static_cast<std::uint64_t>(facts.st_dev), static_cast<std::uint64_t>(facts.st_ino), 0};
}

result<std::filesystem::path> real_directory(const opened_file&, const std::filesystem::path& spelling) {
    std::error_code failure;
    auto resolved = std::filesystem::canonical(spelling, failure);
    if (failure)
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(failure.value()),
                              io_reason::directory_missing);
    return resolved;
}

result<node_kind> inspect_child(const opened_file& directory, const std::filesystem::path& name) {
    struct stat facts{};
    if (retry_interrupted(
            [&] { return fstatat(descriptor_of(directory), name.c_str(), &facts, AT_SYMLINK_NOFOLLOW); }) == -1)
        return system_failure(operation::open_file, static_cast<std::uint32_t>(errno));
    if (S_ISLNK(facts.st_mode))
        return node_kind::link;
    if (S_ISDIR(facts.st_mode))
        return node_kind::directory;
    return S_ISREG(facts.st_mode) ? node_kind::regular : node_kind::other;
}

result<opened_file> open_child_directory(const opened_file& directory, const std::filesystem::path& name) {
    constexpr auto flags = static_cast<int>(directory_flags | static_cast<unsigned>(O_NOFOLLOW));
    const int descriptor = retry_interrupted([&] { return openat(descriptor_of(directory), name.c_str(), flags); });
    if (descriptor == -1)
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(errno), io_reason::directory_missing);
    return file_handle_access::take(descriptor);
}

result<opened_file> open_child_payload(const opened_file& directory, const std::filesystem::path& name) {
    const int descriptor = retry_interrupted(
        [&] { return openat(descriptor_of(directory), name.c_str(), O_RDONLY | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK); });
    if (descriptor == -1)
        return system_failure(operation::open_file, static_cast<std::uint32_t>(errno));
    return file_handle_access::take(descriptor);
}

result<std::filesystem::path> read_link(const opened_file& directory, const std::filesystem::path& name) {
    std::string target(256, '\0');
    for (;;) {
        const auto length = retry_interrupted(
            [&] { return readlinkat(descriptor_of(directory), name.c_str(), target.data(), target.size()); });
        if (length < 0)
            return system_failure(operation::open_file, static_cast<std::uint32_t>(errno));
        const auto count = static_cast<std::size_t>(length);
        if (count < target.size()) {
            target.resize(count);
            return std::filesystem::path(std::move(target));
        }
        target.resize(target.size() * 2);
    }
}

} // namespace khaoz::worlddata::files
