#include "file_windows.hpp"
#include "folder_windows.hpp"
#include "windows_reparse.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstring>
#include <limits>
#include <utility>
#include <winioctl.h>

namespace khaoz::worlddata::files {
namespace {

using nt_create_file = NTSTATUS(NTAPI*)(PHANDLE, ACCESS_MASK, POBJECT_ATTRIBUTES, PIO_STATUS_BLOCK, PLARGE_INTEGER,
                                        ULONG, ULONG, ULONG, ULONG, PVOID, ULONG);
using nt_status_to_error = ULONG(NTAPI*)(NTSTATUS);
constexpr ULONG open_reparse = 0x00200000;
constexpr ULONG synchronous = 0x00000020;

static_assert(windows_name_surrogate(IO_REPARSE_TAG_SYMLINK) ==
              static_cast<bool>(IsReparseTagNameSurrogate(IO_REPARSE_TAG_SYMLINK)));

template <typename Procedure> Procedure ntdll_function(const char* name) noexcept {
    return std::bit_cast<Procedure>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), name));
}

std::filesystem::path dos_path(std::wstring_view path) {
    if (path.starts_with(LR"(\??\)") || path.starts_with(LR"(\\?\)"))
        path.remove_prefix(4);
    if (path.starts_with(LR"(UNC\)"))
        return std::filesystem::path(LR"(\\)" + std::wstring(path.substr(4)));
    return std::filesystem::path(path);
}

template <typename T> T payload_field(std::span<const std::byte> bytes, std::size_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes.data() + offset, sizeof(value));
    return value;
}

struct reparse_target {
    std::wstring substitute;
    DWORD tag;
    bool relative;
};

result<reparse_target> parse_reparse(std::span<const std::byte> bytes) {
    constexpr std::size_t header_size = 8;
    constexpr std::size_t symlink_path = 20;
    constexpr std::size_t junction_path = 16;
    if (bytes.size() < header_size)
        return path_error(operation::open_file);
    const auto tag = payload_field<DWORD>(bytes, 0);
    if (tag != IO_REPARSE_TAG_SYMLINK && tag != IO_REPARSE_TAG_MOUNT_POINT)
        return path_error(operation::open_file);
    const auto data_length = payload_field<USHORT>(bytes, sizeof(DWORD));
    const auto end = header_size + data_length;
    const auto path_offset = tag == IO_REPARSE_TAG_SYMLINK ? symlink_path : junction_path;
    if (end > bytes.size() || end < path_offset)
        return path_error(operation::open_file);
    const auto offset = path_offset + payload_field<USHORT>(bytes, header_size);
    const auto length = payload_field<USHORT>(bytes, header_size + sizeof(USHORT));
    if (offset > end || length == 0 || length > end - offset || offset % sizeof(wchar_t) != 0 ||
        length % sizeof(wchar_t) != 0)
        return path_error(operation::open_file);
    std::wstring target(length / sizeof(wchar_t), L'\0');
    std::memcpy(target.data(), bytes.data() + offset, length);
    if (target.find(L'\0') != std::wstring::npos)
        return path_error(operation::open_file);
    const bool relative = tag == IO_REPARSE_TAG_SYMLINK && (payload_field<ULONG>(bytes, junction_path) & 1U) != 0;
    return reparse_target{std::move(target), tag, relative};
}

result<reparse_target> read_reparse(const opened_file& file) {
    std::array<std::byte, MAXIMUM_REPARSE_DATA_BUFFER_SIZE> data{};
    DWORD length = 0;
    if (!DeviceIoControl(handle_of(file), FSCTL_GET_REPARSE_POINT, nullptr, 0, data.data(),
                         static_cast<DWORD>(data.size()), &length, nullptr))
        return system_failure(operation::open_file, GetLastError());
    return parse_reparse(std::span(data).first(length));
}

bool registered_volume_mount(const opened_file& file) {
    auto parsed = read_reparse(file);
    auto* target = std::get_if<reparse_target>(&parsed);
    if (!target || target->tag != IO_REPARSE_TAG_MOUNT_POINT)
        return false;
    auto& volume = target->substitute;
    if (!volume.starts_with(LR"(\??\Volume{)") || !volume.ends_with(LR"(}\)") || volume.size() != 49)
        return false;
    const std::wstring_view identifier = std::wstring_view(volume).substr(11, 36);
    if (!std::ranges::all_of(identifier, [](wchar_t character) {
            return std::wstring_view(L"0123456789abcdefABCDEF-").find(character) != std::wstring_view::npos;
        }))
        return false;
    volume.replace(0, 4, LR"(\\?\)");
    const auto resolved = real_directory(file, {});
    const auto* mounted_at = std::get_if<std::filesystem::path>(&resolved);
    if (!mounted_at)
        return false;
    std::wstring paths(512, L'\0');
    DWORD required = 0;
    if (!GetVolumePathNamesForVolumeNameW(volume.c_str(), paths.data(), static_cast<DWORD>(paths.size()), &required)) {
        if (GetLastError() != ERROR_MORE_DATA)
            return false;
        paths.resize(required);
        if (!GetVolumePathNamesForVolumeNameW(volume.c_str(), paths.data(), required, &required))
            return false;
    }
    for (std::size_t index = 0; index < paths.size() && paths[index] != L'\0';) {
        const auto separator = paths.find(L'\0', index);
        if (separator == std::wstring::npos)
            return false;
        auto candidate = std::filesystem::path(std::wstring_view(paths).substr(index, separator - index));
        if (!candidate.has_filename())
            candidate = candidate.parent_path();
        if (candidate == *mounted_at)
            return true;
        index = separator + 1;
    }
    return false;
}

struct handle_facts {
    node_kind kind;
    bool data_filter = false;
};

result<handle_facts> inspect_handle(const opened_file& file) {
    const auto handle = handle_of(file);
    if (GetFileType(handle) != FILE_TYPE_DISK)
        return handle_facts{node_kind::other};
    FILE_ATTRIBUTE_TAG_INFO tagged{};
    if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, &tagged, sizeof(tagged))) {
        BY_HANDLE_FILE_INFORMATION classic{};
        if (!GetFileInformationByHandle(handle, &classic))
            return system_failure(operation::open_file, GetLastError());
        tagged.FileAttributes = classic.dwFileAttributes;
    }
    const bool reparse = (tagged.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
    if (reparse && (tagged.ReparseTag == 0 || windows_name_surrogate(tagged.ReparseTag)))
        return handle_facts{node_kind::link};
    if ((tagged.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        return handle_facts{node_kind::directory, reparse};
    return handle_facts{node_kind::regular, reparse};
}

} // namespace

HANDLE handle_of(const opened_file& file) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The owner stores the Win32 HANDLE as an integer.
    return reinterpret_cast<HANDLE>(file_handle_access::get(file));
}

opened_file own_handle(HANDLE handle) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The owner stores the Win32 HANDLE as an integer.
    return file_handle_access::take(reinterpret_cast<std::intptr_t>(handle));
}

DWORD dos_error(NTSTATUS status) noexcept {
    static const auto translate = ntdll_function<nt_status_to_error>("RtlNtStatusToDosError");
    return translate ? translate(status) : ERROR_GEN_FAILURE;
}

error system_failure(operation step, std::uint32_t code, io_reason missing) noexcept {
    auto reason = io_reason::io;
    switch (code) {
    case ERROR_FILE_NOT_FOUND:
        reason = missing;
        break;
    case ERROR_DIRECTORY:
    case ERROR_PATH_NOT_FOUND:
        reason = io_reason::directory_missing;
        break;
    case ERROR_ACCESS_DENIED:
    case ERROR_WRITE_PROTECT:
        reason = io_reason::access_denied;
        break;
    case ERROR_SHARING_VIOLATION:
    case ERROR_LOCK_VIOLATION:
        reason = io_reason::sharing_violation;
        break;
    case ERROR_ALREADY_EXISTS:
    case ERROR_FILE_EXISTS:
        reason = io_reason::already_exists;
        break;
    case ERROR_DISK_FULL:
    case ERROR_HANDLE_DISK_FULL:
        reason = io_reason::disk_full;
        break;
    case ERROR_OUTOFMEMORY:
    case ERROR_NOT_ENOUGH_MEMORY:
        reason = io_reason::out_of_memory;
        break;
    default:
        break;
    }
    return {reason, step, code, {}, {}};
}

namespace {

result<opened_file> open_component(const opened_file& directory, std::wstring text, ACCESS_MASK access, operation step,
                                   ULONG disposition, ULONG sharing, ULONG options) {
    static const auto create = ntdll_function<nt_create_file>("NtCreateFile");
    if (create == nullptr)
        return system_failure(step, ERROR_PROC_NOT_FOUND);
    if (text.size() > std::numeric_limits<USHORT>::max() / sizeof(wchar_t))
        return path_error(step);
    const auto length = static_cast<USHORT>(text.size() * sizeof(wchar_t));
    UNICODE_STRING component{length, length, text.data()};
    OBJECT_ATTRIBUTES attributes{};
    attributes.Length = sizeof(attributes);
    attributes.RootDirectory = handle_of(directory);
    attributes.ObjectName = &component;
    attributes.Attributes = OBJ_CASE_INSENSITIVE;
    IO_STATUS_BLOCK status_block{};
    HANDLE opened = INVALID_HANDLE_VALUE;
    const auto flags = options | synchronous;
    const auto status = create(&opened, access | SYNCHRONIZE, &attributes, &status_block, nullptr,
                               FILE_ATTRIBUTE_NORMAL, sharing, disposition, flags, nullptr, 0);
    if (status < 0)
        return system_failure(step, dos_error(status));
    return own_handle(opened);
}

} // namespace

result<opened_file> open_relative(const opened_file& directory, const std::filesystem::path& name, ACCESS_MASK access,
                                  operation step, ULONG disposition, ULONG sharing, ULONG options) {
    if (!valid_name(name.u16string()))
        return path_error(step);
    return open_component(directory, name.native(), access, step, disposition, sharing, options | open_reparse);
}

result<node_kind> handle_kind(const opened_file& file) {
    const auto facts = inspect_handle(file);
    if (const auto* failure = std::get_if<error>(&facts))
        return *failure;
    return std::get<handle_facts>(facts).kind;
}

result<opened_file> open_directory(const std::filesystem::path& path) {
    if (path.native().find(L'\0') != std::wstring::npos)
        return path_error(operation::open_folder);
    const HANDLE handle = CreateFileW(extended_path(path).c_str(), FILE_READ_ATTRIBUTES | FILE_TRAVERSE, share_all,
                                      nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return system_failure(operation::open_folder, GetLastError(), io_reason::directory_missing);
    auto file = own_handle(handle);
    const auto kind = handle_kind(file);
    if (const auto* failure = std::get_if<error>(&kind))
        return *failure;
    if (std::get<node_kind>(kind) != node_kind::directory)
        return path_error(operation::open_folder, io_reason::directory_missing);
    return file;
}

result<opened_file> open_parent_directory(const opened_file& directory, const std::filesystem::path& spelling) {
    auto parent = open_component(directory, L"..", FILE_READ_ATTRIBUTES | FILE_TRAVERSE, operation::open_folder,
                                 disposition_open, share_all, directory_only);
    if (const auto* failure = std::get_if<error>(&parent)) {
        switch (failure->system_error) {
        case ERROR_INVALID_NAME:
        case ERROR_INVALID_PARAMETER:
        case ERROR_INVALID_FUNCTION:
        case ERROR_NOT_SUPPORTED:
        case ERROR_DIRECTORY:
        case ERROR_FILE_NOT_FOUND:
        case ERROR_PATH_NOT_FOUND:
            return open_directory(spelling.parent_path());
        default:
            break;
        }
    }
    return parent;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Path component equality is symmetric.
bool same_path_component(const std::filesystem::path& left, const std::filesystem::path& right) noexcept {
    if (left == right)
        return true;
    const auto& first = left.native();
    const auto& second = right.native();
    if (first.size() != 2 || second.size() != 2 || first[1] != L':' || second[1] != L':')
        return false;
    return CompareStringOrdinal(first.data(), 1, second.data(), 1, TRUE) == CSTR_EQUAL;
}

result<folder_identity> identify_directory(const opened_file& directory) noexcept {
    FILE_ID_INFO identity{};
    if (GetFileInformationByHandleEx(handle_of(directory), FileIdInfo, &identity, sizeof(identity))) {
        const auto ids = std::bit_cast<std::array<std::uint64_t, 2>>(identity.FileId);
        return folder_identity{identity.VolumeSerialNumber, ids[0], ids[1]};
    }
    BY_HANDLE_FILE_INFORMATION classic{};
    if (!GetFileInformationByHandle(handle_of(directory), &classic))
        return system_failure(operation::open_folder, GetLastError());
    const auto index = (static_cast<std::uint64_t>(classic.nFileIndexHigh) << 32U) | classic.nFileIndexLow;
    return folder_identity{classic.dwVolumeSerialNumber, index, 0};
}

result<std::filesystem::path> real_directory(const opened_file& directory, const std::filesystem::path&) {
    std::wstring path(512, L'\0');
    constexpr auto flags = static_cast<DWORD>(FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
    for (;;) {
        const auto length =
            GetFinalPathNameByHandleW(handle_of(directory), path.data(), static_cast<DWORD>(path.size()), flags);
        if (length == 0)
            return system_failure(operation::open_folder, GetLastError());
        if (length < path.size())
            return dos_path(std::wstring_view(path.data(), length));
        path.resize(length + 1U);
    }
}

result<node_kind> inspect_child(const opened_file& directory, const std::filesystem::path& name) {
    auto opened = open_relative(directory, name, FILE_READ_ATTRIBUTES, operation::open_file);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto& file = std::get<opened_file>(opened);
    const auto kind = handle_kind(file);
    const auto* observed = std::get_if<node_kind>(&kind);
    if (observed && *observed == node_kind::link && registered_volume_mount(file))
        return node_kind::directory;
    return kind;
}

result<opened_file> open_child_directory(const opened_file& directory, const std::filesystem::path& name) {
    auto opened = open_relative(directory, name, FILE_READ_ATTRIBUTES | FILE_TRAVERSE, operation::open_folder);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto& file = std::get<opened_file>(opened);
    const auto facts = inspect_handle(file);
    if (const auto* failure = std::get_if<error>(&facts))
        return *failure;
    const auto observed = std::get<handle_facts>(facts);
    if ((observed.kind == node_kind::directory && observed.data_filter) ||
        (observed.kind == node_kind::link && registered_volume_mount(file)))
        return open_component(directory, name.native(), FILE_READ_ATTRIBUTES | FILE_TRAVERSE, operation::open_folder,
                              disposition_open, share_all, directory_only);
    if (observed.kind != node_kind::directory)
        return path_error(operation::open_folder, io_reason::directory_missing);
    return opened;
}

result<opened_file> open_child_payload(const opened_file& directory, const std::filesystem::path& name) {
    return open_data_file(directory, name, FILE_GENERIC_READ, operation::open_file,
                          FILE_SHARE_READ | FILE_SHARE_DELETE);
}

result<opened_file> open_data_file(const opened_file& directory, const std::filesystem::path& name, ACCESS_MASK access,
                                   operation step, ULONG sharing) {
    auto opened = open_relative(directory, name, access, step, disposition_open, sharing);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto facts = inspect_handle(std::get<opened_file>(opened));
    if (const auto* failure = std::get_if<error>(&facts))
        return *failure;
    const auto observed = std::get<handle_facts>(facts);
    if (observed.kind == node_kind::link)
        return path_error(step);
    if (observed.kind != node_kind::regular)
        return path_error(step, io_reason::not_regular);
    if (observed.data_filter)
        return open_component(directory, name.native(), access, step, disposition_open, sharing, regular_only);
    return opened;
}

result<std::filesystem::path> read_link(const opened_file& directory, const std::filesystem::path& name) {
    auto opened = open_relative(directory, name, FILE_READ_ATTRIBUTES, operation::open_file);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    const auto reparse = read_reparse(std::get<opened_file>(opened));
    if (const auto* failure = std::get_if<error>(&reparse))
        return *failure;
    const auto& target = std::get<reparse_target>(reparse);
    auto decoded = target.relative ? std::filesystem::path(target.substitute) : dos_path(target.substitute);
    if ((target.relative && decoded.has_root_path()) || (!target.relative && !decoded.is_absolute()))
        return path_error(operation::open_file);
    decoded.make_preferred();
    return decoded;
}

} // namespace khaoz::worlddata::files
