#include "foliage_pack_file.hpp"
#include "surface_payload_stamps.hpp"

#include "abi/utf8.hpp"

#include "../common/sha256.hpp"
#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <filesystem>
#include <new>
#include <string>
#include <system_error>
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

surface_storage_failure corrupt(std::optional<refusal> detail = {}) {
    return {surface_patch_status::corrupt, std::move(detail)};
}

surface_storage_failure missing() { return {surface_patch_status::missing, {}}; }

constexpr std::string_view root_budget = "MaxRootBytes";

struct snapshot_rules {
    std::string_view digest;
    std::size_t max_bytes = max_surface_page_bytes;
    bool page = true;
    std::string_view budget = "MaxPageBytes";
    std::optional<std::size_t> expected_bytes{};
};

template <typename Read> surface_file_read read_snapshot(std::int64_t count, snapshot_rules rules, Read read) {
    const std::int64_t minimum = rules.page ? 1 : 0;
    const auto maximum = static_cast<std::int64_t>(rules.max_bytes);
    if (count < minimum || count > maximum) {
        auto refused = refusal(count < minimum ? reason::value_outside_range : reason::work_capacity_exceeded);
        refused.actual_byte_count(count).budget(rules.budget).limit(maximum);
        // C# names the budget of a map.json and no field.
        if (rules.budget != root_budget)
            refused.field_path("ByteCount").actual_integer(count).minimum_integer(minimum).maximum_integer(maximum);
        return corrupt(refused);
    }

    if (rules.expected_bytes && count != static_cast<std::int64_t>(*rules.expected_bytes))
        return corrupt(refusal(reason::schema_array_length_mismatch)
                           .field_path("ByteLength")
                           .actual_byte_count(count)
                           .expected_byte_count(static_cast<std::int64_t>(*rules.expected_bytes)));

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
                           .expected_hash(rules.digest)
                           .expected_byte_count(count)
                           .actual_byte_count(count + 1));
    if (rules.page) {
        const auto actual = tiles::digest_hex(sha256(bytes));
        if (actual != rules.digest)
            return corrupt(refusal(reason::digest_mismatch)
                               .field_path("sha256")
                               .expected_hash(rules.digest)
                               .actual_hash(std::string_view(actual))
                               .expected_byte_count(count)
                               .actual_byte_count(count));
    }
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

bool extended_syntax(std::wstring_view path) { return path.starts_with(LR"(\\?\)") || path.starts_with(LR"(\??\)"); }

// The root is already resolved. Adding the prefix here preserves both UNC and literal device paths.
std::wstring extended_path(const std::filesystem::path& path) {
    const auto& full = path.native();
    if (extended_syntax(full) || full.starts_with(LR"(\\.\)"))
        return full;
    if (full.starts_with(LR"(\\)"))
        return LR"(\\?\UNC\)" + full.substr(2);
    return LR"(\\?\)" + full;
}

surface_file_read read_file(const std::filesystem::path& path, snapshot_rules rules) {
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
    return read_snapshot(size.QuadPart, rules, [&](std::span<std::byte> bytes) -> std::optional<std::size_t> {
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

surface_file_read read_file(const std::filesystem::path& path, snapshot_rules rules) {
    // Links are followed, as C# follows them. O_NONBLOCK keeps a pipe from holding the open, and only a regular
    // file at the end is read.
    const payload_handle file(open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NONBLOCK));
    if (file.handle == -1)
        return errno == ENOENT || errno == ENOTDIR ? missing() : corrupt();
    struct stat facts{};
    if (fstat(file.handle, &facts) == -1 || !S_ISREG(facts.st_mode))
        return corrupt();
    return read_snapshot(facts.st_size, rules,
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

surface_folder_source::surface_folder_source(std::string_view root) noexcept {
    if (root.empty() || root.find('\0') != std::string_view::npos || !abi::valid_utf8(root))
        return;
#ifdef _WIN32
    if (root.find_first_not_of(' ') == std::string_view::npos)
        return;
#endif
    try {
        const std::filesystem::path requested(std::u8string(root.begin(), root.end()));
#ifdef _WIN32
        if (extended_syntax(requested.native())) {
            root_ = requested;
            return;
        }
#endif
        std::error_code error;
        auto absolute = std::filesystem::absolute(requested, error);
        if (error)
            return;
#ifdef _WIN32
        root_ = std::move(absolute);
#else
        root_ = absolute.lexically_normal();
#endif
    } catch (const std::bad_alloc&) {
        root_out_of_memory_ = true;
    } catch (...) {
        root_.clear();
    }
}

static std::filesystem::path payload_file_path(const std::filesystem::path& root, surface_file_kind kind,
                                               std::string_view name) {
    auto path = root;
    path /= "tiles";
    path /= "surfaces";
    path /= std::string(1, static_cast<char>(kind));
    if (kind == surface_file_kind::patch)
        path /= name.substr(0, 2);
    path /= std::string(name) + ".json";
    return path;
}

surface_file_read surface_folder_source::read_verified_name(surface_file_kind kind, std::string_view name) const {
    if (root_.empty())
        return root_out_of_memory_ ? corrupt(refusal(reason::out_of_memory)) : corrupt();
    return read_file(payload_file_path(root_, kind, name), {name});
}

std::optional<surface_file_stamp> stamp_surface_file(const std::filesystem::path& root, surface_file_kind kind,
                                                     std::string_view digest) noexcept {
    try {
        if (root.empty() || validate_surface_digest(digest))
            return std::nullopt;
        const auto path = payload_file_path(root, kind, digest);
        std::error_code error;
        if (!std::filesystem::is_regular_file(std::filesystem::symlink_status(path, error)) || error)
            return std::nullopt;
        const auto bytes = std::filesystem::file_size(path, error);
        if (error)
            return std::nullopt;
        const auto changed = std::filesystem::last_write_time(path, error);
        if (error)
            return std::nullopt;
        return surface_file_stamp{bytes, changed};
    } catch (const std::bad_alloc&) {
        return std::nullopt;
    } catch (...) {
        return std::nullopt;
    }
}

surface_file_read surface_memory_source::read_verified_name(surface_file_kind kind, std::string_view name) const {
    const auto match = std::ranges::find_if(
        files_, [&](const surface_memory_file& file) { return file.kind == kind && file.digest == name; });
    if (match == files_.end())
        return missing();
    const auto length = match->snapshot_length.value_or(static_cast<std::int64_t>(match->bytes.size()));
    auto remaining = match->bytes;
    return read_snapshot(length, {name}, [&](std::span<std::byte> bytes) -> std::optional<std::size_t> {
        const auto count = std::min(bytes.size(), remaining.size());
        std::ranges::copy(remaining.first(count), bytes.begin());
        remaining = remaining.subspan(count);
        return count;
    });
}

namespace {

surface_file_read read_whole_file(const std::filesystem::path& path, snapshot_rules rules) noexcept {
    try {
#ifdef _WIN32
        if (!extended_syntax(path.native()))
            return read_file(std::filesystem::absolute(path), rules);
        return read_file(path, rules);
#else
        // .NET resolves dot segments by text before it opens a file.
        return read_file(std::filesystem::absolute(path).lexically_normal(), rules);
#endif
    } catch (const std::bad_alloc&) {
        return corrupt(refusal(reason::out_of_memory));
    } catch (...) {
        return corrupt();
    }
}

} // namespace

surface_file_read read_tile_snapshot(const std::filesystem::path& path, std::string_view digest,
                                     std::size_t max_bytes) noexcept {
    return read_whole_file(path, {digest, max_bytes, false, "MaxTileBytes"});
}

surface_file_read read_root_snapshot(const std::filesystem::path& path, std::size_t max_bytes) noexcept {
    return read_whole_file(path, {{}, max_bytes, false, root_budget});
}

surface_file_read read_foliage_pack_snapshot(const std::filesystem::path& path, std::size_t expected_bytes,
                                             std::size_t max_bytes) noexcept {
    return read_whole_file(path, {{}, max_bytes, false, "foliage pack bytes", expected_bytes});
}

} // namespace khaoz::worlddata::map
