#include "folder_write_posix.hpp"
#include "file_posix.hpp"
#include "folder_identity_posix.hpp"

#include <algorithm>
#include <cstdio>
#include <dirent.h>
#include <fcntl.h>
#include <string_view>
#include <sys/file.h>
#include <sys/stat.h>
#include <unistd.h>
#include <utility>

namespace khaoz::worlddata::files {
namespace {

int descriptor_of(const opened_file& file) noexcept { return static_cast<int>(file_handle_access::get(file)); }

error last_failure(operation step) noexcept { return system_failure(step, static_cast<std::uint32_t>(errno)); }

outcome check_regular(const opened_file& file, operation step) noexcept {
    struct stat facts{};
    if (retry_interrupted([&] { return fstat(descriptor_of(file), &facts); }) == -1)
        return last_failure(step);
    if (!S_ISREG(facts.st_mode))
        return path_error(step, io_reason::not_regular);
    return {};
}

entry_kind kind_for(node_kind kind) noexcept {
    switch (kind) {
    case node_kind::regular:
        return entry_kind::file;
    case node_kind::directory:
        return entry_kind::folder;
    case node_kind::link:
        return entry_kind::link;
    case node_kind::other:
        return entry_kind::other;
    }
    return entry_kind::other;
}

struct directory_closer {
    void operator()(DIR* stream) const noexcept { closedir(stream); }
};

std::optional<std::u16string> visitor_name(const std::filesystem::path& path) {
    try {
        return path.u16string();
    } catch (const std::filesystem::filesystem_error&) {
        return {};
    }
}

} // namespace

durability platform_durability() noexcept { return durability::local_power_loss; }

result<std::optional<entry_kind>> visit_kind(const result<node_kind>& inspected) noexcept {
    if (const auto* failure = std::get_if<error>(&inspected)) {
        if (failure->reason == io_reason::file_missing)
            return std::optional<entry_kind>{};
        return *failure;
    }
    return std::optional{kind_for(*std::get_if<node_kind>(&inspected))};
}

namespace {

result<bool> flock_exclusivity(int code) noexcept {
    if (code == 0)
        return true;
    if (code == ENOTSUP || code == EOPNOTSUPP || code == ENOLCK || code == ENOSYS)
        return false;
    if (code == EWOULDBLOCK || code == EAGAIN)
        return error{io_reason::lock_busy, operation::lock, static_cast<std::uint32_t>(code), {}, {}};
    return system_failure(operation::lock, static_cast<std::uint32_t>(code));
}

outcome flush_world_volume(const opened_file& world, durability) noexcept {
    const auto descriptor =
        retry_interrupted([&] { return openat(descriptor_of(world), ".", O_RDONLY | O_DIRECTORY | O_CLOEXEC); });
    if (descriptor == -1)
        return last_failure(operation::flush_folder);
    const auto readable = file_handle_access::take(descriptor);
    if (flush_volume_barrier(descriptor_of(readable)) == 0)
        return {};
    const auto code = errno;
    if (code == ENOSYS || code == ENOTSUP || code == EOPNOTSUPP || code == EINVAL)
        return {};
    return last_failure(operation::flush_folder);
}

result<bool> may_write_parent(const std::filesystem::path& path) noexcept {
    if (retry_interrupted([&] { return faccessat(AT_FDCWD, path.c_str(), W_OK, AT_EACCESS); }) == 0)
        return true;
    const auto failure = last_failure(operation::flush_folder);
    if (failure.reason == io_reason::access_denied)
        return false;
    return failure;
}

} // namespace

result<lease_file> make_flock_lease(opened_file file, int code) noexcept {
    const auto exclusivity = flock_exclusivity(code);
    if (const auto* failure = std::get_if<error>(&exclusivity))
        return *failure;
    return lease_file{std::move(file), *std::get_if<bool>(&exclusivity)};
}

void release_lock(const opened_file& file) noexcept {
    static_cast<void>(retry_interrupted([&] { return flock(descriptor_of(file), LOCK_UN); }));
}

outcome create_lock_directory(const std::filesystem::path& path) {
    std::error_code failure;
    std::filesystem::create_directories(path, failure);
    if (failure)
        return system_failure(operation::create_folder, static_cast<std::uint32_t>(failure.value()));
    return {};
}

result<lease_file> acquire_lease(const opened_file& directory, const std::filesystem::path& name) {
    const int parent = descriptor_of(directory);
    if (retry_interrupted([&] { return faccessat(parent, ".", W_OK, AT_EACCESS); }) == -1)
        return last_failure(operation::lock);
    constexpr unsigned flags = O_RDWR | O_CLOEXEC | O_NOFOLLOW | O_NONBLOCK;
    const auto open_existing = [&] {
        return retry_interrupted([&] { return openat(parent, name.c_str(), static_cast<int>(flags)); });
    };
    int descriptor = open_existing();
    if (descriptor == -1 && errno == ENOENT) {
        // Simultaneous nonexclusive O_CREAT can return ENOENT on Darwin.
        constexpr auto create_flags = static_cast<int>(flags | static_cast<unsigned>(O_CREAT | O_EXCL));
        descriptor = retry_interrupted([&] { return openat(parent, name.c_str(), create_flags, 0666); });
        if (descriptor == -1 && (errno == EEXIST || errno == ENOENT))
            descriptor = open_existing();
    }
    if (descriptor == -1)
        return last_failure(operation::lock);
    auto file = file_handle_access::take(descriptor);
    const auto checked = check_regular(file, operation::lock);
    if (const auto* failure = std::get_if<error>(&checked))
        return *failure;
    const auto locked = retry_interrupted([&] { return flock(descriptor, LOCK_EX | LOCK_NB); });
    return make_flock_lease(std::move(file), locked == -1 ? errno : 0);
}

outcome create_subdirectory(const opened_file& parent, const std::filesystem::path& name) {
    if (retry_interrupted([&] { return mkdirat(descriptor_of(parent), name.c_str(), 0777); }) == -1)
        return last_failure(operation::create_folder);
    return {};
}

result<opened_file> create_exclusive(const opened_file& parent, const std::filesystem::path& name) {
    const int descriptor = retry_interrupted([&] {
        return openat(descriptor_of(parent), name.c_str(), O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC | O_NOFOLLOW, 0666);
    });
    if (descriptor == -1)
        return last_failure(operation::create_file);
    return file_handle_access::take(descriptor);
}

result<opened_file> open_flushable(const opened_file& parent, const std::filesystem::path& name) {
    auto opened = open_child_payload(parent, name);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto checked = check_regular(std::get<opened_file>(opened), operation::flush_file);
    if (const auto* failure = std::get_if<error>(&checked))
        return *failure;
    return opened;
}

result<folder_identity> child_identity(const opened_file& parent, const std::filesystem::path& name) {
    const auto identity = read_posix_identity(descriptor_of(parent), name.c_str(), operation::open_file);
    if (const auto* failure = std::get_if<error>(&identity))
        return *failure;
    const auto& facts = std::get<posix_node_identity>(identity);
    if (S_ISLNK(facts.mode))
        return path_error(operation::open_file);
    if (!S_ISREG(facts.mode))
        return path_error(operation::open_file, io_reason::not_regular);
    return facts.id;
}

outcome write_payload(const opened_file& file, std::span<const std::byte> bytes) noexcept {
    while (!bytes.empty()) {
        const auto length = std::min(bytes.size(), max_transfer);
        const auto count = retry_interrupted([&] { return write(descriptor_of(file), bytes.data(), length); });
        if (count < 0)
            return last_failure(operation::write);
        if (count == 0)
            return path_error(operation::write, io_reason::io);
        bytes = bytes.subspan(static_cast<std::size_t>(count));
    }
    return {};
}

outcome flush_payload(const opened_file& file, durability guarantee) noexcept {
    if (flush_file_barrier(descriptor_of(file), guarantee) == -1)
        return last_failure(operation::flush_file);
    return {};
}

outcome flush_folder(const opened_file& folder, durability guarantee) noexcept {
    const auto descriptor =
        retry_interrupted([&] { return openat(descriptor_of(folder), ".", O_RDONLY | O_DIRECTORY | O_CLOEXEC); });
    if (descriptor == -1)
        return last_failure(operation::flush_folder);
    auto readable = file_handle_access::take(descriptor);
    if (flush_directory_barrier(descriptor_of(readable), guarantee) == -1)
        return last_failure(operation::flush_folder);
    return {};
}

outcome flush_parent_directories(const opened_file& world, const std::filesystem::path& spelling, std::uint64_t volume,
                                 durability guarantee, const parent_barriers& barriers) {
    auto physical = real_directory(world, spelling);
    if (const auto* failure = std::get_if<error>(&physical))
        return *failure;
    auto path = std::get<std::filesystem::path>(std::move(physical));
    while (path != path.parent_path()) {
        path = path.parent_path();
        auto ancestor = open_directory(path);
        outcome flushed;
        if (const auto* failure = std::get_if<error>(&ancestor)) {
            flushed = *failure;
        } else {
            const auto& parent = std::get<opened_file>(ancestor);
            const auto identity = identify_directory(parent);
            if (const auto* identity_failure = std::get_if<error>(&identity))
                return *identity_failure;
            if (std::get<folder_identity>(identity).volume != volume)
                break;
            flushed = barriers.directory(parent, guarantee);
        }
        const auto* failure = std::get_if<error>(&flushed);
        if (!failure)
            continue;
        if (failure->reason != io_reason::access_denied)
            return *failure;
        const auto writable = may_write_parent(path);
        if (const auto* denied = std::get_if<error>(&writable))
            return *denied;
        if (std::get<bool>(writable))
            return barriers.volume(world, guarantee);
    }
    return {};
}

outcome flush_created_parents(const opened_file& world, const std::filesystem::path& spelling, std::uint64_t volume,
                              durability guarantee) {
    return flush_parent_directories(world, spelling, volume, guarantee,
                                    {.directory = flush_folder, .volume = flush_world_volume});
}

outcome finish_payload(opened_file& file) noexcept {
    const auto descriptor = static_cast<int>(file_handle_access::release(file));
    if (close(descriptor) == -1)
        return last_failure(operation::close);
    return {};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The names follow the operating system's rename order.
rename_result replace_child(const opened_file& parent, const std::filesystem::path& source,
                            const std::filesystem::path& destination) {
    if (source == destination)
        return {rename_effect::unchanged, {}};
    const auto descriptor = descriptor_of(parent);
    if (renameat(descriptor, source.c_str(), descriptor, destination.c_str()) == 0)
        return {rename_effect::replaced, {}};
    const auto failure = last_failure(operation::rename);
    return {rename_failure_effect(failure.system_error), failure};
}

rename_effect rename_failure_effect(std::uint32_t code) noexcept {
    switch (code) {
    case EACCES:
    case EPERM:
    case EBUSY:
    case EEXIST:
    case EISDIR:
    case ENOTDIR:
    case ENOSPC:
    case EROFS:
    case EXDEV:
        return rename_effect::unchanged;
    default:
        return rename_effect::unknown;
    }
}

outcome remove_child(const opened_file& parent, const std::filesystem::path& name) {
    if (unlinkat(descriptor_of(parent), name.c_str(), 0) == -1)
        return last_failure(operation::remove);
    return {};
}

outcome visit_children(const opened_file& parent, const std::function<bool(std::u16string_view, entry_kind)>& visitor) {
    const int descriptor =
        retry_interrupted([&] { return openat(descriptor_of(parent), ".", O_RDONLY | O_DIRECTORY | O_CLOEXEC); });
    if (descriptor == -1)
        return last_failure(operation::list);
    auto owner = file_handle_access::take(descriptor);
    const std::unique_ptr<DIR, directory_closer> stream(fdopendir(descriptor));
    if (!stream)
        return last_failure(operation::list);
    file_handle_access::release(owner);
    for (;;) {
        errno = 0;
        const dirent* entry = readdir(stream.get());
        if (entry == nullptr) {
            if (errno == 0)
                return {};
            if (errno == EINTR)
                continue;
            return last_failure(operation::list);
        }
        const std::string_view name(entry->d_name);
        if (name == "." || name == "..")
            continue;
        const std::filesystem::path component(name);
        const auto text = visitor_name(component);
        if (!text)
            continue;
        const auto listed = visit_kind(inspect_child(parent, component));
        if (const auto* failure = std::get_if<error>(&listed))
            return *failure;
        const auto kind = std::get<std::optional<entry_kind>>(listed);
        if (kind && !visitor(*text, *kind))
            return {};
    }
}

} // namespace khaoz::worlddata::files
