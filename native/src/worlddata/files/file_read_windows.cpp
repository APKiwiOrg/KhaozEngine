#include "file_handle.hpp"
#include "file_windows.hpp"

#include <algorithm>
#include <limits>
#include <string_view>
#define NOMINMAX
#include <windows.h>

namespace khaoz::worlddata::files {
namespace {

read_failure failed_read(DWORD code) noexcept {
    auto reason = read_reason::io;
    switch (code) {
    case ERROR_FILE_NOT_FOUND:
        reason = read_reason::file_missing;
        break;
    case ERROR_PATH_NOT_FOUND:
    case ERROR_DIRECTORY:
        reason = read_reason::directory_missing;
        break;
    case ERROR_ACCESS_DENIED:
        reason = read_reason::access_denied;
        break;
    case ERROR_SHARING_VIOLATION:
    case ERROR_LOCK_VIOLATION:
        reason = read_reason::sharing_violation;
        break;
    case ERROR_NOT_ENOUGH_MEMORY:
    case ERROR_OUTOFMEMORY:
        reason = read_reason::out_of_memory;
        break;
    default:
        break;
    }
    return {reason, code, {}, {}};
}

HANDLE native_handle(const opened_file& file) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The owner stores the Win32 HANDLE as an integer.
    return reinterpret_cast<HANDLE>(file_handle_access::get(file));
}

bool literal_path(std::wstring_view path) noexcept {
    return path.starts_with(LR"(\\?\)") || path.starts_with(LR"(\??\)") || path.starts_with(LR"(\\.\)");
}

} // namespace

std::wstring extended_path(const std::filesystem::path& path) {
    const auto& spelling = path.native();
    if (literal_path(spelling))
        return spelling;
    auto full = std::filesystem::absolute(path).lexically_normal().make_preferred().native();
    // GetFullPathName turns a device name such as NUL into a device path.
    if (literal_path(full))
        return full;
    if (full.starts_with(LR"(\\)"))
        return LR"(\\?\UNC\)" + full.substr(2);
    return LR"(\\?\)" + full;
}

void close_file(std::intptr_t handle) noexcept {
    if (handle != file_handle_access::invalid)
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The owner stores the Win32 HANDLE as an integer.
        CloseHandle(reinterpret_cast<HANDLE>(handle));
}

open_result open_read(const std::filesystem::path& path) {
    if (path.native().find(L'\0') != std::wstring::npos)
        return failed_read(ERROR_INVALID_NAME);
    // With the backup privilege, which a service has, FILE_FLAG_BACKUP_SEMANTICS skips sharing and access rights.
    const HANDLE handle = CreateFileW(extended_path(path).c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE,
                                      nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (handle == INVALID_HANDLE_VALUE)
        return failed_read(GetLastError());
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The owner stores the Win32 HANDLE as an integer.
    return file_handle_access::take(reinterpret_cast<std::intptr_t>(handle));
}

measure_result measure_file(const opened_file& file) noexcept {
    const HANDLE handle = native_handle(file);
    if (GetFileType(handle) != FILE_TYPE_DISK)
        return read_failure{read_reason::not_regular, 0, {}, {}};
    BY_HANDLE_FILE_INFORMATION facts{};
    if (!GetFileInformationByHandle(handle, &facts))
        return failed_read(GetLastError());
    if ((facts.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
        return failed_read(ERROR_ACCESS_DENIED);
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(handle, &size))
        return failed_read(GetLastError());
    if (size.QuadPart < 0)
        return failed_read(ERROR_READ_FAULT);
    return static_cast<std::uint64_t>(size.QuadPart);
}

chunk_result read_chunk(const opened_file& file, std::span<std::byte> bytes, std::uint64_t offset) noexcept {
    LARGE_INTEGER position{};
    position.QuadPart = static_cast<LONGLONG>(offset);
    const HANDLE handle = native_handle(file);
    if (!SetFilePointerEx(handle, position, nullptr, FILE_BEGIN))
        return failed_read(GetLastError());
    const auto length = static_cast<DWORD>(std::min<std::size_t>(bytes.size(), std::numeric_limits<DWORD>::max()));
    DWORD count = 0;
    if (!ReadFile(handle, bytes.data(), length, &count, nullptr)) {
        const auto code = GetLastError();
        if (code != ERROR_HANDLE_EOF)
            return failed_read(code);
    }
    return static_cast<std::size_t>(count);
}

} // namespace khaoz::worlddata::files
