#pragma once

#include "folder_os.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <winternl.h>

namespace khaoz::worlddata::files {

inline constexpr ULONG share_all = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
inline constexpr ULONG disposition_open = 1;
inline constexpr ULONG disposition_create = 2;
inline constexpr ULONG disposition_open_if = 3;
inline constexpr ULONG directory_only = 0x00000001;
inline constexpr ULONG regular_only = 0x00000040;

HANDLE handle_of(const opened_file& file) noexcept;
opened_file own_handle(HANDLE handle) noexcept;
DWORD dos_error(NTSTATUS status) noexcept;
result<opened_file> open_relative(const opened_file& directory, const std::filesystem::path& name, ACCESS_MASK access,
                                  operation step, ULONG disposition = disposition_open, ULONG sharing = share_all,
                                  ULONG options = 0);
result<node_kind> handle_kind(const opened_file& file);
result<opened_file> open_listing(const opened_file& directory);
outcome require_writable_directory(const opened_file& directory);
result<opened_file> open_data_file(const opened_file& directory, const std::filesystem::path& name, ACCESS_MASK access,
                                   operation step, ULONG sharing);

} // namespace khaoz::worlddata::files
