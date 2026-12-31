#include "file_windows.hpp"
#include "folder_windows.hpp"
#include "folder_write_os.hpp"
#include "windows_reparse.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstring>
#include <limits>
#include <utility>

namespace khaoz::worlddata::files {
namespace {

using nt_set_information_file = NTSTATUS(NTAPI*)(HANDLE, PIO_STATUS_BLOCK, PVOID, ULONG, FILE_INFORMATION_CLASS);
constexpr auto rename_classic = static_cast<FILE_INFORMATION_CLASS>(10);
constexpr auto rename_extended = static_cast<FILE_INFORMATION_CLASS>(65);
constexpr auto disposition_classic = static_cast<FILE_INFORMATION_CLASS>(13);
constexpr auto disposition_extended = static_cast<FILE_INFORMATION_CLASS>(64);
constexpr ULONG replace_existing = 1;
constexpr ULONG delete_entry = 1;
constexpr ULONG posix_semantics = 2;

struct rename_information {
    ULONG flags;
    HANDLE directory;
    ULONG name_bytes;
    wchar_t name[1];
};

static_assert(offsetof(rename_information, name) == offsetof(FILE_RENAME_INFO, FileName));
static_assert(sizeof(rename_information) == sizeof(FILE_RENAME_INFO));

constexpr std::size_t rename_request_size(std::size_t name_bytes) noexcept {
    return sizeof(rename_information) + name_bytes;
}

static_assert(rename_request_size(sizeof(wchar_t)) == sizeof(FILE_RENAME_INFO) + sizeof(wchar_t));

error last_failure(operation step) noexcept { return system_failure(step, GetLastError()); }

DWORD set_information(const opened_file& file, FILE_INFORMATION_CLASS kind, void* payload, ULONG length) noexcept {
    static const auto set =
        std::bit_cast<nt_set_information_file>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtSetInformationFile"));
    if (!set)
        return ERROR_PROC_NOT_FOUND;
    IO_STATUS_BLOCK result{};
    const auto status = set(handle_of(file), &result, payload, length, kind);
    return status < 0 ? dos_error(status) : ERROR_SUCCESS;
}

result<opened_file> open_regular(const opened_file& parent, const std::filesystem::path& name, ACCESS_MASK access,
                                 operation step, ULONG disposition = disposition_open, ULONG sharing = share_all) {
    auto file = open_relative(parent, name, access | FILE_READ_ATTRIBUTES, step, disposition, sharing);
    if (const auto* failure = std::get_if<error>(&file))
        return *failure;
    const auto kind = handle_kind(std::get<opened_file>(file));
    if (const auto* failure = std::get_if<error>(&kind))
        return *failure;
    const auto observed = std::get<node_kind>(kind);
    if (observed == node_kind::link)
        return path_error(step);
    if (observed != node_kind::regular)
        return path_error(step, io_reason::not_regular);
    return file;
}

bool supports_classic_retry(DWORD code) noexcept {
    return code == ERROR_NOT_SUPPORTED || code == ERROR_INVALID_FUNCTION || code == ERROR_INVALID_PARAMETER ||
           code == ERROR_CALL_NOT_IMPLEMENTED;
}

} // namespace

rename_effect rename_failure_effect(std::uint32_t code) noexcept {
    switch (code) {
    case ERROR_ACCESS_DENIED:
    case ERROR_ALREADY_EXISTS:
    case ERROR_FILE_EXISTS:
    case ERROR_INVALID_FUNCTION:
    case ERROR_INVALID_NAME:
    case ERROR_INVALID_PARAMETER:
    case ERROR_NOT_SAME_DEVICE:
    case ERROR_NOT_SUPPORTED:
    case ERROR_SHARING_VIOLATION:
    case ERROR_LOCK_VIOLATION:
    case ERROR_WRITE_PROTECT:
        return rename_effect::unchanged;
    default:
        return rename_effect::unknown;
    }
}

namespace {

entry_kind listed_kind(DWORD attributes, DWORD reparse_tag) noexcept {
    if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 && (reparse_tag == 0 || windows_name_surrogate(reparse_tag)))
        return entry_kind::link;
    if ((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        return entry_kind::folder;
    return (attributes & FILE_ATTRIBUTE_DEVICE) != 0 ? entry_kind::other : entry_kind::file;
}

result<bool> visit_batch(std::span<const std::byte> batch,
                         const std::function<bool(std::u16string_view, entry_kind)>& visitor) {
    constexpr auto header_size = offsetof(FILE_FULL_DIR_INFO, FileName);
    for (;;) {
        if (batch.size() < header_size)
            return path_error(operation::list, io_reason::io);
        FILE_FULL_DIR_INFO record{};
        std::memcpy(&record, batch.data(), header_size);
        const auto length = static_cast<std::size_t>(record.FileNameLength);
        if (length == 0 || length % sizeof(char16_t) != 0 || length > batch.size() - header_size)
            return path_error(operation::list, io_reason::io);
        std::u16string text(length / sizeof(char16_t), u'\0');
        std::memcpy(text.data(), batch.data() + header_size, length);
        // FileFullDirectoryInfo stores the reparse tag in EaSize for tagged entries.
        if (text != u"." && text != u".." && !visitor(text, listed_kind(record.FileAttributes, record.EaSize)))
            return false;
        if (record.NextEntryOffset == 0)
            return true;
        if (record.NextEntryOffset < header_size + length || record.NextEntryOffset >= batch.size())
            return path_error(operation::list, io_reason::io);
        batch = batch.subspan(record.NextEntryOffset);
    }
}

} // namespace

durability platform_durability() noexcept { return durability::process_exit; }

outcome create_lock_directory(const std::filesystem::path& path) {
    const auto normalized = path.lexically_normal().make_preferred();
    auto current = path_anchor(normalized);
    if (current.empty())
        return path_error(operation::create_folder, io_reason::directory_missing);
    auto component = normalized.begin();
    for (auto anchor_part = current.begin(); anchor_part != current.end(); ++anchor_part)
        ++component;
    for (; component != normalized.end(); ++component) {
        if (component->empty())
            continue;
        current /= *component;
        if (!CreateDirectoryW(extended_path(current).c_str(), nullptr)) {
            const auto code = GetLastError();
            if (code != ERROR_ALREADY_EXISTS)
                return system_failure(operation::create_folder, code);
        }
    }
    return {};
}

// The handle cannot be inherited, so closing it is what frees the file.
void release_lock(const opened_file&) noexcept {}

result<lease_file> acquire_lease(const opened_file& directory, const std::filesystem::path& name) {
    const auto writable = require_writable_directory(directory);
    if (const auto* failure = std::get_if<error>(&writable))
        return *failure;
    auto opened =
        open_regular(directory, name, FILE_GENERIC_READ | FILE_GENERIC_WRITE, operation::lock, disposition_open_if, 0);
    if (const auto* failure = std::get_if<error>(&opened)) {
        auto problem = *failure;
        if (problem.reason == io_reason::sharing_violation)
            problem.reason = io_reason::lock_busy;
        return problem;
    }
    return lease_file{std::get<opened_file>(std::move(opened)), true};
}

outcome create_subdirectory(const opened_file& parent, const std::filesystem::path& name) {
    auto opened = open_relative(parent, name, FILE_READ_ATTRIBUTES, operation::create_folder, disposition_create,
                                share_all, directory_only);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    return {};
}

result<opened_file> create_exclusive(const opened_file& parent, const std::filesystem::path& name) {
    return open_relative(parent, name, FILE_GENERIC_WRITE | FILE_READ_ATTRIBUTES, operation::create_file,
                         disposition_create, FILE_SHARE_READ | FILE_SHARE_DELETE, regular_only);
}

result<opened_file> open_flushable(const opened_file& parent, const std::filesystem::path& name) {
    return open_data_file(parent, name, FILE_GENERIC_WRITE, operation::flush_file, share_all);
}

result<folder_identity> child_identity(const opened_file& parent, const std::filesystem::path& name) {
    auto opened = open_regular(parent, name, FILE_READ_ATTRIBUTES, operation::open_file);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    return identify_directory(std::get<opened_file>(opened));
}

outcome write_payload(const opened_file& file, std::span<const std::byte> bytes) noexcept {
    while (!bytes.empty()) {
        const auto length = static_cast<DWORD>(std::min<std::size_t>(bytes.size(), std::numeric_limits<DWORD>::max()));
        DWORD written = 0;
        if (!WriteFile(handle_of(file), bytes.data(), length, &written, nullptr))
            return last_failure(operation::write);
        if (written == 0)
            return path_error(operation::write, io_reason::io);
        bytes = bytes.subspan(written);
    }
    return {};
}

outcome flush_payload(const opened_file& file, durability guarantee) noexcept {
    if (guarantee == durability::local_power_loss)
        return system_failure(operation::flush_file, ERROR_NOT_SUPPORTED);
    if (!FlushFileBuffers(handle_of(file)))
        return last_failure(operation::flush_file);
    return {};
}

outcome flush_folder(const opened_file&, durability guarantee) noexcept {
    if (guarantee == durability::local_power_loss)
        return system_failure(operation::flush_folder, ERROR_NOT_SUPPORTED);
    return {};
}

outcome flush_created_parents(const opened_file& world, const std::filesystem::path&, std::uint64_t,
                              durability guarantee) {
    return flush_folder(world, guarantee);
}

outcome finish_payload(opened_file& file) noexcept {
    const auto handle = handle_of(file);
    file_handle_access::release(file);
    if (!CloseHandle(handle))
        return last_failure(operation::close);
    return {};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The names follow the operating system's rename order.
rename_result replace_child(const opened_file& parent, const std::filesystem::path& source,
                            const std::filesystem::path& destination) {
    if (source == destination)
        return {rename_effect::unchanged, {}};
    auto opened = open_regular(parent, source, DELETE, operation::rename);
    if (const auto* failure = std::get_if<error>(&opened))
        return {rename_effect::unchanged, *failure};
    const auto& file = std::get<opened_file>(opened);
    const auto length = destination.native().size() * sizeof(wchar_t);
    if (length > std::numeric_limits<USHORT>::max())
        return {rename_effect::unchanged, path_error(operation::rename)};
    constexpr auto header_size = offsetof(rename_information, name);
    const auto name_bytes = static_cast<ULONG>(length);
    const auto directory = handle_of(parent);
    auto flags = replace_existing | posix_semantics;
    std::vector<std::byte> buffer(rename_request_size(length));
    std::memcpy(buffer.data(), &flags, sizeof(flags));
    std::memcpy(buffer.data() + offsetof(rename_information, directory), &directory, sizeof(directory));
    std::memcpy(buffer.data() + offsetof(rename_information, name_bytes), &name_bytes, sizeof(name_bytes));
    std::memcpy(buffer.data() + header_size, destination.c_str(), length);
    auto code = set_information(file, rename_extended, buffer.data(), static_cast<ULONG>(buffer.size()));
    if (supports_classic_retry(code)) {
        flags = replace_existing;
        std::memcpy(buffer.data(), &flags, sizeof(flags));
        code = set_information(file, rename_classic, buffer.data(), static_cast<ULONG>(buffer.size()));
    }
    if (code == ERROR_SUCCESS)
        return {rename_effect::replaced, {}};
    return {rename_failure_effect(code), system_failure(operation::rename, code)};
}

outcome remove_child(const opened_file& parent, const std::filesystem::path& name) {
    auto opened = open_regular(parent, name, DELETE, operation::remove);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& file = std::get<opened_file>(opened);
    ULONG flags = delete_entry | posix_semantics;
    auto code = set_information(file, disposition_extended, &flags, sizeof(flags));
    if (supports_classic_retry(code)) {
        BOOLEAN remove = TRUE;
        code = set_information(file, disposition_classic, &remove, sizeof(remove));
    }
    if (code != ERROR_SUCCESS)
        return system_failure(operation::remove, code);
    return finish_payload(file);
}

outcome visit_children(const opened_file& parent, const std::function<bool(std::u16string_view, entry_kind)>& visitor) {
    auto opened = open_listing(parent);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto& directory = std::get<opened_file>(opened);
    alignas(FILE_FULL_DIR_INFO) std::array<std::byte, 16384> buffer{};
    auto info = FileFullDirectoryRestartInfo;
    for (;;) {
        if (!GetFileInformationByHandleEx(handle_of(directory), info, buffer.data(),
                                          static_cast<DWORD>(buffer.size()))) {
            const auto code = GetLastError();
            if (code == ERROR_NO_MORE_FILES || code == ERROR_FILE_NOT_FOUND)
                return {};
            return system_failure(operation::list, code);
        }
        const auto visited = visit_batch(buffer, visitor);
        if (const auto* failure = std::get_if<error>(&visited))
            return *failure;
        if (!std::get<bool>(visited))
            return {};
        info = FileFullDirectoryInfo;
    }
}

} // namespace khaoz::worlddata::files
