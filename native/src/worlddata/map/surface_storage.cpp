#include "surface_storage.hpp"

#include "abi/utf8.hpp"

#include "../common/sha256.hpp"
#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <string>
#include <utility>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <filesystem>
#else
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

surface_storage_failure corrupt(std::optional<refusal> detail = {}) {
    return {surface_patch_status::corrupt, std::move(detail)};
}

surface_storage_failure missing() { return {surface_patch_status::missing, {}}; }

template <typename Read> surface_file_read read_snapshot(std::int64_t count, std::string_view digest, Read read) {
    if (count < 1 || std::cmp_greater(count, max_surface_page_bytes))
        return corrupt(refusal(count < 1 ? reason::value_outside_range : reason::work_capacity_exceeded)
                           .field_path("ByteCount")
                           .actual_byte_count(count)
                           .actual_integer(count)
                           .minimum_integer(1)
                           .maximum_integer(max_surface_page_bytes)
                           .budget("MaxPageBytes")
                           .limit(max_surface_page_bytes));

    std::vector<std::byte> bytes(static_cast<std::size_t>(count));
    std::span<std::byte> remaining(bytes);
    while (!remaining.empty()) {
        const auto consumed = read(remaining);
        if (!consumed || *consumed == 0)
            return corrupt();
        remaining = remaining.subspan(*consumed);
    }
    std::byte trailing{};
    const auto extra = read(std::span(&trailing, 1));
    if (!extra)
        return corrupt();
    if (*extra)
        return corrupt(refusal(reason::storage_read_changed)
                           .field_path("ByteCount")
                           .expected_hash(digest)
                           .expected_byte_count(count)
                           .actual_byte_count(count + 1));
    const auto actual = tiles::digest_hex(sha256(bytes));
    if (actual != digest)
        return corrupt(refusal(reason::digest_mismatch)
                           .field_path("sha256")
                           .expected_hash(digest)
                           .actual_hash(std::string_view(actual))
                           .expected_byte_count(count)
                           .actual_byte_count(count));
    return bytes;
}

#ifdef _WIN32

class payload_handle {
  public:
    payload_handle() = default;
    payload_handle(const payload_handle&) = delete;
    payload_handle& operator=(const payload_handle&) = delete;
    ~payload_handle() {
        if (handle != INVALID_HANDLE_VALUE)
            CloseHandle(handle);
    }

    HANDLE handle = INVALID_HANDLE_VALUE;
};

using folder_path = std::filesystem::path;

surface_storage_failure open_failure(DWORD error) {
    return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? missing() : corrupt();
}

std::optional<surface_storage_failure> open_component(payload_handle& file, const folder_path& path, bool directory,
                                                      bool root = false) {
    const DWORD flags = (root ? 0 : FILE_FLAG_OPEN_REPARSE_POINT) | (directory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
    const DWORD sharing = FILE_SHARE_READ | (directory ? FILE_SHARE_WRITE : FILE_SHARE_DELETE);
    file.handle = CreateFileW(path.c_str(), directory ? FILE_READ_ATTRIBUTES : GENERIC_READ, sharing, nullptr,
                              OPEN_EXISTING, flags, nullptr);
    if (file.handle == INVALID_HANDLE_VALUE)
        return open_failure(GetLastError());
    BY_HANDLE_FILE_INFORMATION facts{};
    if (!GetFileInformationByHandle(file.handle, &facts) || GetFileType(file.handle) != FILE_TYPE_DISK ||
        (!root && (facts.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) ||
        ((facts.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) != directory)
        return corrupt();
    return {};
}

surface_file_read read_handle(const payload_handle& file, std::string_view digest) {
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file.handle, &size))
        return corrupt();
    return read_snapshot(size.QuadPart, digest, [&](std::span<std::byte> bytes) -> std::optional<std::size_t> {
        DWORD count = 0;
        if (!ReadFile(file.handle, bytes.data(), static_cast<DWORD>(bytes.size()), &count, nullptr))
            return {};
        return count;
    });
}

#else

class payload_handle {
  public:
    payload_handle() = default;
    payload_handle(const payload_handle&) = delete;
    payload_handle& operator=(const payload_handle&) = delete;
    ~payload_handle() {
        if (handle != -1)
            close(handle);
    }

    int handle = -1;
};

surface_storage_failure open_failure(int error) { return error == ENOENT ? missing() : corrupt(); }

std::optional<surface_storage_failure> open_component(payload_handle& file, int parent, const char* path,
                                                      bool directory, bool root = false) {
    const int flags = O_RDONLY | O_CLOEXEC | O_NONBLOCK | (directory ? O_DIRECTORY : 0) | (root ? 0 : O_NOFOLLOW);
    file.handle = openat(parent, path, flags);
    if (file.handle == -1)
        return open_failure(errno);
    return {};
}

std::optional<std::size_t> read_some(int file, std::span<std::byte> bytes) {
    ssize_t count;
    do {
        count = read(file, bytes.data(), bytes.size());
    } while (count == -1 && errno == EINTR);
    if (count < 0)
        return {};
    return static_cast<std::size_t>(count);
}

surface_file_read read_handle(const payload_handle& file, std::string_view digest) {
    struct stat facts{};
    if (fstat(file.handle, &facts) == -1 || !S_ISREG(facts.st_mode))
        return corrupt();
    return read_snapshot(facts.st_size, digest,
                         [&](std::span<std::byte> bytes) { return read_some(file.handle, bytes); });
}

#endif

} // namespace

std::optional<refusal> validate_surface_digest(std::string_view digest) noexcept {
    if (digest.size() != 64 ||
        !std::ranges::all_of(digest, [](char c) { return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'); }))
        return refusal(reason::digest_malformed).field_path("sha256").actual_hash(digest);
    return {};
}

surface_file_read surface_file_source::read(surface_file_kind kind, std::string_view digest) const noexcept {
    if (auto invalid = validate_surface_digest(digest))
        return corrupt(std::move(invalid));
    if (kind != surface_file_kind::patch && kind != surface_file_kind::directory && kind != surface_file_kind::index)
        return corrupt();
    try {
        return read_verified_name(kind, digest);
    } catch (const std::bad_alloc&) {
        return corrupt(refusal(reason::out_of_memory));
    } catch (...) {
        return corrupt();
    }
}

surface_file_read surface_folder_source::read_verified_name(surface_file_kind kind, std::string_view name) const {
    if (root_.empty() || root_.find('\0') != std::string_view::npos || !abi::valid_utf8(root_))
        return corrupt();

    const std::string kind_folder(1, static_cast<char>(kind));
    const std::string shard(name.substr(0, 2));
    const std::string leaf = std::string(name) + ".json";
    const std::array<const char*, 4> components{"tiles", "surfaces", kind_folder.c_str(), shard.c_str()};
    const std::size_t folders = kind == surface_file_kind::patch ? 4 : 3;
    std::array<payload_handle, 6> handles;
#ifdef _WIN32
    folder_path path(std::u8string(root_.begin(), root_.end()));
    if (auto failure = open_component(handles[0], path, true, true))
        return *failure;
    for (std::size_t i = 0; i < folders; ++i) {
        path /= components[i];
        if (auto failure = open_component(handles[i + 1], path, true))
            return *failure;
    }
    if (auto failure = open_component(handles.back(), path / leaf, false))
        return *failure;
#else
    if (auto failure = open_component(handles[0], AT_FDCWD, std::string(root_).c_str(), true, true))
        return *failure;
    for (std::size_t i = 0; i < folders; ++i) {
        if (auto failure = open_component(handles[i + 1], handles[i].handle, components[i], true))
            return *failure;
    }
    if (auto failure = open_component(handles.back(), handles[folders].handle, leaf.c_str(), false))
        return *failure;
#endif
    return read_handle(handles.back(), name);
}

surface_file_read surface_memory_source::read_verified_name(surface_file_kind kind, std::string_view name) const {
    const auto match = std::ranges::find_if(
        files_, [&](const surface_memory_file& file) { return file.kind == kind && file.digest == name; });
    if (match == files_.end())
        return missing();
    const auto length = match->snapshot_length.value_or(static_cast<std::int64_t>(match->bytes.size()));
    auto remaining = match->bytes;
    return read_snapshot(length, name, [&](std::span<std::byte> bytes) -> std::optional<std::size_t> {
        const auto count = std::min(bytes.size(), remaining.size());
        std::ranges::copy(remaining.first(count), bytes.begin());
        remaining = remaining.subspan(count);
        return count;
    });
}

} // namespace khaoz::worlddata::map
