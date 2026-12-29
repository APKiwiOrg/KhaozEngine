#pragma once

#include <filesystem>
#include <fstream>

#ifdef _WIN32
#define NOMINMAX
#include <windows.h>

#include <sddl.h>
#else
#include <sys/wait.h>
#include <unistd.h>
#endif

namespace khaoz::test {

#ifdef _WIN32
inline bool set_fixture_dacl(const std::filesystem::path& path, const wchar_t* acl) noexcept {
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl, SDDL_REVISION_1, &descriptor, nullptr))
        return false;
    const auto changed =
        SetFileSecurityW(path.c_str(), DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION, descriptor);
    LocalFree(descriptor);
    return changed != 0;
}
#endif

inline bool set_write_access(const std::filesystem::path& path, bool writable) noexcept {
#ifdef _WIN32
    return set_fixture_dacl(path, writable ? L"D:(A;;FA;;;WD)" : L"D:(D;;0x00000006;;;WD)(A;;FA;;;WD)");
#else
    using permissions = std::filesystem::perms;
    std::error_code error;
    const bool directory = std::filesystem::is_directory(path, error);
    if (error)
        return false;
    auto access = permissions::owner_read | permissions::group_read | permissions::others_read;
    if (directory)
        access |= permissions::owner_exec | permissions::group_exec | permissions::others_exec;
    if (writable)
        access |= permissions::owner_write;
    std::filesystem::permissions(path, access, error);
    return !error;
#endif
}

inline bool deny_fixture_read(const std::filesystem::path& path) noexcept {
#ifdef _WIN32
    return set_fixture_dacl(path, L"D:(D;;0x00000001;;;WD)(A;;FA;;;WD)");
#else
    std::error_code error;
    std::filesystem::permissions(path, std::filesystem::perms::none, error);
    return !error;
#endif
}

struct restore_file_access {
    const std::filesystem::path& path;
    ~restore_file_access() { static_cast<void>(set_write_access(path, true)); }
};

template <class Read> int as_reader(Read read) {
#ifndef _WIN32
    if (geteuid() == 0) {
        const auto pid = fork();
        if (pid == 0) {
            constexpr auto unprivileged = 65534;
            _exit(setgid(unprivileged) == 0 && setuid(unprivileged) == 0 ? read() : 9);
        }
        int status = 0;
        if (pid < 0 || waitpid(pid, &status, 0) != pid || !WIFEXITED(status))
            return 10;
        return WEXITSTATUS(status);
    }
#endif
    return read();
}

} // namespace khaoz::test
