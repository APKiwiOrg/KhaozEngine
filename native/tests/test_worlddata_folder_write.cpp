#include "worlddata/files/file_handle.hpp"
#include "worlddata/files/folder_write.hpp"
#include "worlddata/files/folder_write_os.hpp"
#include "worlddata_file_fixture.hpp"

#include <algorithm>
#include <array>
#include <doctest/doctest.h>
#include <optional>
#include <ostream>
#include <stdexcept>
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
    if (const auto* failure = std::get_if<error>(&answer)) {
        INFO("reason ", static_cast<unsigned>(failure->reason), " step ", static_cast<unsigned>(failure->step),
             " system error ", failure->system_error);
        REQUIRE(std::holds_alternative<T>(answer));
    }
    return std::get<T>(std::move(answer));
}

void expect_success(const outcome& answer) {
    if (const auto* failure = std::get_if<error>(&answer)) {
        INFO("reason ", static_cast<unsigned>(failure->reason), " step ", static_cast<unsigned>(failure->step),
             " system error ", failure->system_error);
        REQUIRE(std::holds_alternative<std::monostate>(answer));
    }
}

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

/// A child process that keeps a copy of every file open at its start until this ends.
class open_file_holder {
  public:
    open_file_holder() {
        std::array<int, 2> ends{};
        REQUIRE(pipe(ends.data()) == 0);
        child_ = fork();
        if (child_ == 0) {
            close(ends[1]);
            char byte = 0;
            _exit(retry_interrupted([&] { return ::read(ends[0], &byte, 1); }) == 0 ? 0 : 1);
        }
        close(ends[0]);
        until_closed_ = ends[1];
        REQUIRE(child_ != -1);
    }
    open_file_holder(const open_file_holder&) = delete;
    open_file_holder& operator=(const open_file_holder&) = delete;
    ~open_file_holder() {
        close(until_closed_);
        int status = 0;
        CHECK(retry_interrupted([&] { return waitpid(child_, &status, 0); }) == child_);
        CHECK(status == 0);
    }

  private:
    pid_t child_ = -1;
    int until_closed_ = -1;
};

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
TEST_CASE("a lock ends with its owner while a child process still holds the open file" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto path = fixture.path / "world";
    bool fails = false;
    SUBCASE("released") {}
    SUBCASE("unwound by an exception") { fails = true; }
    std::optional<open_file_holder> child;
    const auto save = [&] {
        const auto lock = take(locked_folder::acquire(path, true));
        REQUIRE(lock.exclusive());
        child.emplace();
        if (fails)
            throw std::runtime_error("the save failed");
    };
    if (fails)
        CHECK_THROWS_AS(save(), std::runtime_error);
    else
        save();
    const auto next = take(locked_folder::acquire(path, false));
    CHECK(next.exclusive());
}

TEST_CASE("an unsupported POSIX lock is admitted without exclusivity" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto path = fixture.path / "lease";
    put_file(path, "");
    const auto directory = take(open_directory(fixture.path));
    for (const auto code : {ENOTSUP, ENOLCK, ENOSYS, EOPNOTSUPP}) {
        auto lease = take(make_flock_lease(take(open_child_payload(directory, "lease")), code));
        CHECK_FALSE(lease.exclusive);
        expect_snapshot(read_file(lease.handle, 0), "");
    }
    expect_error(make_flock_lease(take(open_child_payload(directory, "lease")), EWOULDBLOCK), io_reason::lock_busy);
    expect_error(make_flock_lease(take(open_child_payload(directory, "lease")), EACCES), io_reason::access_denied);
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

TEST_CASE("a writable search-only parent requires a volume barrier on first save" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto parent = fixture.path / "search-only";
    const auto world = parent / "world";
    if (geteuid() == 0)
        REQUIRE(chown(fixture.path.c_str(), 65534, 65534) == 0);
    const auto checked = in_child([&] {
        if (geteuid() == 0 && (setgid(65534) != 0 || setuid(65534) != 0))
            return 1;
        if (mkdir(parent.c_str(), 0300) != 0)
            return 2;
        const auto reader = ::open(parent.c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC);
        if (reader != -1) {
            close(reader);
            return 3;
        }
        if (errno != EACCES)
            return 4;
        auto locked = locked_folder::acquire(world, true);
        if (std::holds_alternative<error>(locked))
            return 5;
        auto opened = open_directory(world);
        const auto* held = std::get_if<opened_file>(&opened);
        if (!held)
            return 6;
        const auto identity = identify_directory(*held);
        const auto* expected = std::get_if<folder_identity>(&identity);
        if (!expected)
            return 7;
        bool sealed_volume = false;
        const auto record = [&](const opened_file& volume_handle, durability guarantee) -> outcome {
            const auto observed = identify_directory(volume_handle);
            const auto* observed_id = std::get_if<folder_identity>(&observed);
            sealed_volume = observed_id && *observed_id == *expected && guarantee == durability::local_power_loss;
            return {};
        };
        const auto barriers_completed =
            flush_parent_directories(*held, world, expected->volume, durability::local_power_loss,
                                     {.directory = flush_folder, .volume = record});
        return std::holds_alternative<std::monostate>(barriers_completed) && sealed_volume ? 0 : 8;
    });
    if (std::filesystem::exists(parent))
        REQUIRE(chmod(parent.c_str(), 0700) == 0);
    CHECK(checked == 0);
}

TEST_CASE("a failed barrier on an intermediate parent keeps its system error" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto middle = fixture.path / "middle";
    const auto world = middle / "parent" / "world";
    std::filesystem::create_directories(world);
    const auto root = take(open_directory(world));
    const auto volume = take(identify_directory(root)).volume;
    const auto failed_parent = take(identify_directory(take(open_directory(middle))));
    const auto fail_in_middle = [&](const opened_file& directory, durability guarantee) -> outcome {
        const auto observed = take(identify_directory(directory));
        if (observed == failed_parent)
            return system_failure(operation::flush_folder, EIO);
        return flush_folder(directory, guarantee);
    };
    const auto answer = flush_parent_directories(root, world, volume, durability::local_power_loss,
                                                 {.directory = fail_in_middle, .volume = flush_folder});
    const auto* failure = std::get_if<error>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->step == operation::flush_folder);
    CHECK(failure->system_error == EIO);
}

TEST_CASE("a checked POSIX close reports a descriptor already closed" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    put_file(fixture.path / "file", "");
    const auto directory = take(open_directory(fixture.path));
    auto file = take(open_child_payload(directory, "file"));
    REQUIRE(close(static_cast<int>(file_handle_access::get(file))) == 0);
    const auto closed = finish_payload(file);
    const auto* failure = std::get_if<error>(&closed);
    REQUIRE(failure != nullptr);
    CHECK(failure->step == operation::close);
    CHECK(failure->system_error == EBADF);
}
#endif

#ifdef _WIN32
TEST_CASE("an NT path creates its missing folders and locks the same world" * doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    const auto path = std::filesystem::absolute(fixture.path) / "new" / "world";
    const std::filesystem::path spelling(LR"(\??\)" + path.native());
    const auto lock = take(locked_folder::acquire(spelling, true));
    CHECK(lock.exclusive());
    CHECK(std::filesystem::exists(path / ".tileworld-save.lock"));
    expect_error(locked_folder::acquire(path, false), io_reason::lock_busy);
    put_file(path / "payload", "data");
    const auto folder = take(read_folder::open(spelling));
    const std::array names{std::get<entry_name>(entry_name::parse(u"payload"))};
    CHECK(take(folder.read(names, {4})).bytes.size() == 4);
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

    const auto identity_error = [](const opened_file&) noexcept -> result<folder_identity> {
        return error{io_reason::io, operation::measure, 412, {}, {}};
    };
    const auto failed = lock.create_fresh(folder_part::root, staging, identity_error);
    const auto* first = std::get_if<error>(&failed);
    REQUIRE(first);
    CHECK(first->system_error == 412);
    CHECK_FALSE(std::filesystem::exists(fixture.path / "stage"));
    expect_error(lock.create_fresh(folder_part::root, destination, identity_error), io_reason::already_exists);
    expect_snapshot(read_file(fixture.path / "current", old_bytes.size()), old_bytes);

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

sealed_file stage_payload(locked_folder& lock, folder_part part, const entry_name& name, std::string_view bytes) {
    auto fresh = take(lock.create_fresh(part, name));
    expect_success(fresh.write(std::as_bytes(std::span(bytes))));
    expect_success(fresh.flush(lock.guarantee()));
    return take(std::move(fresh).seal());
}

TEST_CASE("any file system publishes whole contents and removes a name when its reader closes" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    auto lock = take(locked_folder::acquire(fixture.path, false));
    const auto destination = take(entry_name::parse(u"a"));
    const auto staging = take(entry_name::parse(u"s"));
    const std::string_view old_bytes = "old content";
    const std::string_view new_bytes = "new content";
    put_file(fixture.path / "a", old_bytes);
    auto sealed = stage_payload(lock, folder_part::root, staging, new_bytes);
    rename_effect effect = rename_effect::unknown;
    {
        const auto current = open_read(fixture.path / "a");
        REQUIRE(std::holds_alternative<opened_file>(current));
        const auto replaced = lock.replace(sealed, destination);
        effect = replaced.effect;
        REQUIRE(effect != rename_effect::unknown);
        CHECK(replaced.failure.has_value() == (effect == rename_effect::unchanged));
        expect_snapshot(read_file(std::get<opened_file>(current), old_bytes.size()), old_bytes);
        const auto expected = effect == rename_effect::replaced ? new_bytes : old_bytes;
        expect_snapshot(read_file(fixture.path / "a", expected.size()), expected);
    }
    if (effect == rename_effect::unchanged) {
        const auto replaced = lock.replace(sealed, destination);
        REQUIRE_FALSE(replaced.failure.has_value());
        CHECK(replaced.effect == rename_effect::replaced);
    }
    expect_snapshot(read_file(fixture.path / "a", new_bytes.size()), new_bytes);
    expect_success(lock.ensure_regions());
    put_file(fixture.path / "regions" / "s", new_bytes);
    expect_success(lock.flush_existing(folder_part::regions, staging, lock.guarantee()));
    const auto promoted = lock.promote_region(staging, destination);
    REQUIRE_FALSE(promoted.failure.has_value());
    CHECK(promoted.effect == rename_effect::replaced);
    {
        const auto path = fixture.path / "regions" / "a";
        const auto current = open_read(path);
        REQUIRE(std::holds_alternative<opened_file>(current));
        expect_success(lock.remove_regular(folder_part::regions, destination));
        expect_snapshot(read_file(std::get<opened_file>(current), new_bytes.size()), new_bytes);
    }
    CHECK_FALSE(std::filesystem::exists(fixture.path / "regions" / "a"));
}

TEST_CASE("replacement refused by a destination folder leaves both names unchanged" *
          doctest::test_suite("folder_write")) {
    const temporary_folder fixture;
    auto lock = take(locked_folder::acquire(fixture.path, false));
    std::filesystem::create_directory(fixture.path / "target");
    put_file(fixture.path / "target" / "marker", "original");
    auto sealed = stage_payload(lock, folder_part::root, take(entry_name::parse(u"stage")), "staged");
    const auto failed = lock.replace(sealed, take(entry_name::parse(u"target")));
    REQUIRE(failed.failure.has_value());
    CHECK(failed.effect == rename_effect::unchanged);
    expect_snapshot(read_file(fixture.path / "target" / "marker", 16), "original");
    expect_snapshot(read_file(fixture.path / "stage", 16), "staged");
}

TEST_CASE("rename errors distinguish known refusals from ambiguous failures" * doctest::test_suite("folder_write")) {
#ifdef _WIN32
    constexpr std::array<std::pair<std::uint32_t, rename_effect>, 4> cases = {{
        {ERROR_ACCESS_DENIED, rename_effect::unchanged},
        {ERROR_SHARING_VIOLATION, rename_effect::unchanged},
        {ERROR_NETNAME_DELETED, rename_effect::unknown},
        {ERROR_IO_DEVICE, rename_effect::unknown},
    }};
#else
    constexpr std::array<std::pair<std::uint32_t, rename_effect>, 4> cases = {{
        {EACCES, rename_effect::unchanged},
        {EXDEV, rename_effect::unchanged},
        {EIO, rename_effect::unknown},
        {ECONNRESET, rename_effect::unknown},
    }};
#endif
    for (const auto& [code, expected] : cases) {
        CAPTURE(code);
        CHECK(rename_failure_effect(code) == expected);
    }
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
