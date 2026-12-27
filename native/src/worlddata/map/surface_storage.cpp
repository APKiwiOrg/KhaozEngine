#include "surface_storage.hpp"

#include "abi/utf8.hpp"

#include "../common/sha256.hpp"
#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <filesystem>
#include <new>
#include <string>
#include <utility>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

surface_storage_failure corrupt(std::optional<refusal> detail = {}) { return {surface_patch_status::corrupt, detail}; }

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
    explicit payload_handle(HANDLE opened) noexcept : handle(opened) {}
    payload_handle(const payload_handle&) = delete;
    payload_handle& operator=(const payload_handle&) = delete;
    ~payload_handle() {
        if (handle != INVALID_HANDLE_VALUE)
            CloseHandle(handle);
    }

    const HANDLE handle;
};

// CreateFileW refuses a path over 260 characters unless it is absolute and carries the \\?\ prefix, as .NET gives it.
std::wstring extended_path(const std::filesystem::path& path) {
    const auto full = std::filesystem::absolute(path).wstring();
    if (full.starts_with(L"\\\\?\\") || full.starts_with(L"\\\\.\\"))
        return full;
    if (full.starts_with(L"\\\\"))
        return L"\\\\?\\UNC\\" + full.substr(2);
    return L"\\\\?\\" + full;
}

surface_file_read read_file(const std::filesystem::path& path, std::string_view digest) {
    // Links are followed, as C# follows them, so the checks are on what was opened.
    const payload_handle file(CreateFileW(extended_path(path).c_str(), GENERIC_READ,
                                          FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                                          FILE_ATTRIBUTE_NORMAL, nullptr));
    if (file.handle == INVALID_HANDLE_VALUE) {
        const auto error = GetLastError();
        return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? missing() : corrupt();
    }
    BY_HANDLE_FILE_INFORMATION facts{};
    LARGE_INTEGER size{};
    if (GetFileType(file.handle) != FILE_TYPE_DISK || !GetFileInformationByHandle(file.handle, &facts) ||
        (facts.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0 || !GetFileSizeEx(file.handle, &size))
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
    explicit payload_handle(int opened) noexcept : handle(opened) {}
    payload_handle(const payload_handle&) = delete;
    payload_handle& operator=(const payload_handle&) = delete;
    ~payload_handle() {
        if (handle != -1)
            close(handle);
    }

    const int handle;
};

std::optional<std::size_t> read_some(int file, std::span<std::byte> bytes) {
    ssize_t count;
    do {
        count = read(file, bytes.data(), bytes.size());
    } while (count == -1 && errno == EINTR);
    if (count < 0)
        return {};
    return static_cast<std::size_t>(count);
}

surface_file_read read_file(const std::filesystem::path& path, std::string_view digest) {
    // Links are followed, as C# follows them. O_NONBLOCK keeps a pipe from holding the open, and only a regular
    // file at the end is read.
    const payload_handle file(open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NONBLOCK));
    if (file.handle == -1)
        return errno == ENOENT || errno == ENOTDIR ? missing() : corrupt();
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
        return corrupt(invalid);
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
    if (root_.empty() || root_.find('\0') != std::string::npos || !abi::valid_utf8(root_))
        return corrupt();
    std::filesystem::path path(std::u8string(root_.begin(), root_.end()));
    path /= "tiles";
    path /= "surfaces";
    path /= std::string(1, static_cast<char>(kind));
    if (kind == surface_file_kind::patch)
        path /= name.substr(0, 2);
    path /= std::string(name) + ".json";
    return read_file(path, name);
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
