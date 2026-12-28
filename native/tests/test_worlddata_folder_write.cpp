#include "worlddata/files/file_handle.hpp"
#include "worlddata/files/folder_write.hpp"
#include "worlddata_file_fixture.hpp"

#include <algorithm>
#include <array>
#include <doctest/doctest.h>
#include <ostream>
#include <utility>

#ifdef _WIN32
#define NOMINMAX
#include <windows.h>

#include <sddl.h>
#else
#include "worlddata/files/file_posix.hpp"
#include "worlddata/files/folder_write_posix.hpp"

#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>
#endif

namespace khaoz::worlddata::files::test {
namespace {

template <typename T> T take(result<T> answer) {
    REQUIRE(std::holds_alternative<T>(answer));
    return std::get<T>(std::move(answer));
}

void expect_success(const outcome& answer) { REQUIRE(std::holds_alternative<std::monostate>(answer)); }

template <typename T> void expect_error(const result<T>& answer, io_reason reason) {
    const auto* failure = std::get_if<error>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->reason == reason);
}

void expect_snapshot(const read_result& answer, std::string_view expected) {
    const auto* payload = std::get_if<std::vector<std::byte>>(&answer);
    REQUIRE(payload != nullptr);
    CHECK(std::ranges::equal(*payload, std::as_bytes(std::span(expected))));
}

#ifdef _WIN32

int lock_probe(const std::array<std::filesystem::path, 2>& spellings) {
    std::wstring executable(32768, L'\0');
    const auto length = GetModuleFileNameW(nullptr, executable.data(), static_cast<DWORD>(executable.size()));
    REQUIRE(length != 0);
    REQUIRE(length < executable.size());
    executable.resize(length);
    const auto helper = std::filesystem::path(executable).parent_path() / "khaoz_native_file_lock_child.exe";
    auto command =
        L"\"" + helper.native() + L"\" \"" + spellings[0].native() + L"\" \"" + spellings[1].native() + L"\"";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    REQUIRE(CreateProcessW(helper.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr,
                           &startup, &process));
    CloseHandle(process.hThread);
    const auto waited = WaitForSingleObject(process.hProcess, INFINITE);
    DWORD exit_code = 1;
    const auto obtained = GetExitCodeProcess(process.hProcess, &exit_code);
    CloseHandle(process.hProcess);
    REQUIRE(waited == WAIT_OBJECT_0);
    REQUIRE(obtained != 0);
    return static_cast<int>(exit_code);
}

void check_denied_folder(const std::filesystem::path& path) {
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    REQUIRE(ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:(D;;0x6;;;WD)(A;;FA;;;WD)", SDDL_REVISION_1,
                                                                 &descriptor, nullptr));
    SECURITY_ATTRIBUTES attributes{sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE};
    const auto created = CreateDirectoryW(path.c_str(), &attributes);
    LocalFree(descriptor);
    REQUIRE(created != 0);
    const auto control = path / "control";
    const auto writable =
        CreateFileW(control.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    const auto code = GetLastError();
    if (writable != INVALID_HANDLE_VALUE)
        CloseHandle(writable);
    REQUIRE(writable == INVALID_HANDLE_VALUE);
    REQUIRE(code == ERROR_ACCESS_DENIED);
    expect_error(locked_folder::acquire(path, false), io_reason::access_denied);
    CHECK_FALSE(std::filesystem::exists(path / ".tileworld-save.lock"));
}

#else

template <typename Probe> int in_child(Probe probe) {
    const auto child = fork();
    REQUIRE(child != -1);
    if (child == 0)
        _exit(probe());
    int status = 0;
    REQUIRE(retry_interrupted([&] { return waitpid(child, &status, 0); }) == child);
    REQUIRE(WIFEXITED(status));
    return WEXITSTATUS(status);
}

int lock_probe(const std::array<std::filesystem::path, 2>& spellings) {
    return in_child([&] {
        const auto busy = [](const std::filesystem::path& path) {
            const auto answer = locked_folder::acquire(path, false);
            const auto* failure = std::get_if<error>(&answer);
            return failure && failure->reason == io_reason::lock_busy;
        };
        return std::ranges::all_of(spellings, busy) ? 0 : 1;
    });
}

void check_denied_folder(const std::filesystem::path& path) {
    const auto fixture_parent = path.parent_path();
    std::filesystem::permissions(fixture_parent, std::filesystem::perms::owner_all |
                                                     std::filesystem::perms::group_exec |
                                                     std::filesystem::perms::others_exec);
    REQUIRE(mkdir(path.c_str(), 0555) == 0);
    const auto control = path / "control";
    const auto observed = in_child([&] {
        if (geteuid() == 0 && (setgid(65534) != 0 || setuid(65534) != 0))
            return 2;
        struct stat facts{};
        if (stat(path.c_str(), &facts) == -1 || !S_ISDIR(facts.st_mode))
            return 6;
        const auto descriptor = ::open(control.c_str(), O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
        if (descriptor != -1) {
            close(descriptor);
            return 3;
        }
        if (errno != EACCES)
            return 4;
        const auto answer = locked_folder::acquire(path, false);
        const auto* failure = std::get_if<error>(&answer);
        return failure && failure->reason == io_reason::access_denied ? 0 : 5;
    });
    std::filesystem::permissions(path, std::filesystem::perms::owner_all);
    CHECK(observed == 0);
    CHECK_FALSE(std::filesystem::exists(path / ".tileworld-save.lock"));
}

#endif

TEST_CASE("the persistent lock excludes a second process through either spelling" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto path = fixture.path / "world";
    const auto alias = fixture.path / "alias";
    {
        const auto lock = take(locked_folder::acquire(path, true));
        REQUIRE(lock.exclusive());
        std::filesystem::create_directory_symlink(path, alias);
        CHECK(lock_probe({path, alias}) == 0);
    }
    const auto reacquired = take(locked_folder::acquire(alias, false));
    CHECK(reacquired.exclusive());
    CHECK(std::filesystem::file_size(path / ".tileworld-save.lock") == 0);
}

#ifndef _WIN32
TEST_CASE("an unsupported POSIX lock is admitted without exclusivity" * doctest::test_suite("folder_write")) {
    CHECK_FALSE(take(flock_exclusivity(ENOTSUP)));
    CHECK_FALSE(take(flock_exclusivity(ENOLCK)));
    CHECK_FALSE(take(flock_exclusivity(ENOSYS)));
    CHECK_FALSE(take(flock_exclusivity(EOPNOTSUPP)));
    expect_error(flock_exclusivity(EWOULDBLOCK), io_reason::lock_busy);
    expect_error(flock_exclusivity(EACCES), io_reason::access_denied);
}

TEST_CASE("unsupported barriers use platform fallbacks and device errors still fail" *
          doctest::test_suite("folder_write")) {
    CHECK(mac_full_sync_unsupported(ENOTSUP));
    CHECK(mac_full_sync_unsupported(EINVAL));
    CHECK_FALSE(mac_full_sync_unsupported(EIO));
    CHECK(linux_directory_sync_unsupported(EINVAL));
    CHECK_FALSE(linux_directory_sync_unsupported(ENOTSUP));
    CHECK_FALSE(linux_directory_sync_unsupported(EIO));
}
#endif

TEST_CASE("lock acquisition refuses a folder where creating a file is denied" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    check_denied_folder(fixture.path / "read-only");
}

TEST_CASE("sealed replacement preserves the old bytes for an already open reader" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto destination = take(entry_name::parse(u"current"));
    const auto staging = take(entry_name::parse(u"stage"));
    const std::string_view old_bytes = "old bytes";
    const std::string_view new_bytes = "new bytes";
    put_file(fixture.path / "current", old_bytes);
    auto lock = take(locked_folder::acquire(fixture.path, false));
    auto existing = open_read(fixture.path / "current");
    REQUIRE(std::holds_alternative<opened_file>(existing));
    const auto& reader = std::get<opened_file>(existing);

    const auto unflushed_name = take(entry_name::parse(u"unflushed"));
    auto unflushed = take(lock.create_fresh(folder_part::root, unflushed_name));
    expect_success(unflushed.write(std::as_bytes(std::span(new_bytes))));
    expect_error(std::move(unflushed).seal(), io_reason::invalid_state);
    auto fresh = take(lock.create_fresh(folder_part::root, staging));
    expect_error(lock.create_fresh(folder_part::root, staging), io_reason::already_exists);
    expect_success(fresh.write(std::as_bytes(std::span(new_bytes))));
    expect_success(fresh.flush(lock.guarantee()));
    auto sealed = take(std::move(fresh).seal());
    const auto published = lock.replace(sealed, destination);
    REQUIRE_FALSE(published.failure.has_value());
    CHECK(published.effect == rename_effect::replaced);
    expect_snapshot(read_file(reader, old_bytes.size()), old_bytes);
    expect_snapshot(read_file(fixture.path / "current", new_bytes.size()), new_bytes);
    CHECK_FALSE(std::filesystem::exists(fixture.path / "stage"));
    const auto repeated = lock.replace(sealed, destination);
    CHECK(repeated.effect == rename_effect::unchanged);
    REQUIRE(repeated.failure.has_value());
    CHECK(repeated.failure.value_or(error{}).reason == io_reason::invalid_state);
}

TEST_CASE("regions can be flushed, promoted and removed through exact regular names" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto world = fixture.path / "parent" / "world";
    auto lock = take(locked_folder::acquire(world, true));
    expect_success(lock.ensure_regions());
    expect_success(lock.ensure_regions());
    const auto staged = take(entry_name::parse(u"stage"));
    const auto normal = take(entry_name::parse(u"normal"));
    const std::string_view bytes = "staged";
    put_file(world / "regions" / "stage", bytes);
    expect_success(lock.flush_existing(folder_part::regions, staged, lock.guarantee()));
    expect_success(lock.flush_directory(folder_part::root, lock.guarantee()));
    expect_success(lock.flush_directory(folder_part::created_parents, lock.guarantee()));
    const auto promoted = lock.promote_region(staged, normal);
    REQUIRE_FALSE(promoted.failure.has_value());
    CHECK(promoted.effect == rename_effect::replaced);
    expect_success(lock.flush_directory(folder_part::regions, lock.guarantee()));
    auto loaded = take(lock.read(folder_part::regions, normal, {bytes.size()}));
    CHECK(std::ranges::equal(loaded.bytes, std::as_bytes(std::span(bytes))));
    std::filesystem::create_hard_link(world / "regions" / "normal", world / "regions" / "stage");
    const auto same_file = lock.promote_region(staged, normal);
    REQUIRE_FALSE(same_file.failure.has_value());
    CHECK(same_file.effect == rename_effect::unchanged);
    CHECK(std::filesystem::exists(world / "regions" / "stage"));
    const auto reader = open_read(world / "regions" / "normal");
    REQUIRE(std::holds_alternative<opened_file>(reader));
    expect_success(lock.remove_regular(folder_part::regions, normal));
    CHECK_FALSE(std::filesystem::exists(world / "regions" / "normal"));
    expect_snapshot(read_file(std::get<opened_file>(reader), bytes.size()), bytes);
}

TEST_CASE("visits classify links without following them and honor early stop" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    auto lock = take(locked_folder::acquire(fixture.path, false));
    expect_success(lock.ensure_regions());
    const auto directory = fixture.path / "regions";
    put_file(directory / "payload", "kept");
    std::filesystem::create_directory(directory / "folder");
    std::filesystem::create_symlink("payload", directory / "link");
    std::vector<std::pair<std::u16string, entry_kind>> found;
    const auto all = [&](std::u16string_view name, entry_kind kind) {
        found.emplace_back(name, kind);
        return true;
    };
    expect_success(lock.visit(folder_part::regions, all));
    std::ranges::sort(found);
    const std::vector<std::pair<std::u16string, entry_kind>> expected = {
        {u"folder", entry_kind::folder}, {u"link", entry_kind::link}, {u"payload", entry_kind::file}};
    CHECK(found == expected);
    found.clear();
    const auto stop = [&](std::u16string_view name, entry_kind kind) {
        found.emplace_back(name, kind);
        return false;
    };
    expect_success(lock.visit(folder_part::regions, stop));
    CHECK(found.size() == 1);
    const auto link = take(entry_name::parse(u"link"));
    expect_error(lock.remove_regular(folder_part::regions, link), io_reason::unsafe_path);
    expect_error(lock.read(folder_part::regions, link, {16}), io_reason::unsafe_path);
    expect_snapshot(read_file(directory / "payload", 16), "kept");
#ifndef _WIN32
    const error disappeared{io_reason::file_missing, operation::open_file, ENOENT, {}, {}};
    const error denied{io_reason::access_denied, operation::open_file, EACCES, {}, {}};
    CHECK_FALSE(take(visit_kind(disappeared)).has_value());
    expect_error(visit_kind(denied), io_reason::access_denied);
#endif
}

} // namespace
} // namespace khaoz::worlddata::files::test
