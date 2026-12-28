#include "worlddata/files/file_snapshot.hpp"
#include "worlddata_file_fixture.hpp"

#include <doctest/doctest.h>
#include <ostream>

#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
#else
#include <sys/mman.h>
#include <sys/stat.h>
#endif

namespace khaoz::worlddata::files::test {
namespace {

void check_failure(const read_result& answer, read_reason reason) {
    const auto* failure = std::get_if<read_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->reason == reason);
    CHECK_FALSE(failure->expected_bytes.has_value());
    CHECK_FALSE(failure->actual_bytes.has_value());
}

void check_sizes(const read_result& answer, read_reason reason, std::uint64_t expected, std::uint64_t actual) {
    const auto* failure = std::get_if<read_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->reason == reason);
    REQUIRE(failure->expected_bytes.has_value());
    REQUIRE(failure->actual_bytes.has_value());
    CHECK(failure->expected_bytes.value_or(0) == expected);
    CHECK(failure->actual_bytes.value_or(0) == actual);
}

TEST_CASE("a bounded file read preserves bytes through the exact limit" * doctest::test_suite("file_read")) {
    const temporary_folder folder;
    const auto path = folder.path / "payload";
    const std::string_view payload("a\0b", 3);
    put_file(path, payload);
    const auto answer = read_file(path, payload.size());
    const auto* bytes = std::get_if<std::vector<std::byte>>(&answer);
    REQUIRE(bytes != nullptr);
    CHECK(std::ranges::equal(*bytes, std::as_bytes(std::span(payload))));
    check_sizes(read_file(path, payload.size() - 1), read_reason::too_large, payload.size() - 1, payload.size());

    const auto empty_path = folder.path / "empty";
    put_file(empty_path, "");
    const auto empty = read_file(empty_path, 0);
    REQUIRE(std::holds_alternative<std::vector<std::byte>>(empty));
    CHECK(std::get<std::vector<std::byte>>(empty).empty());
}

TEST_CASE("finished paths distinguish a missing leaf, missing parent and directory leaf" *
          doctest::test_suite("file_read")) {
    const temporary_folder folder;
    const auto regular = folder.path / "regular";
    put_file(regular, "data");
    check_failure(read_file(folder.path / "absent", 4), read_reason::file_missing);
    check_failure(read_file(folder.path / "absent" / "leaf", 4), read_reason::directory_missing);
    check_failure(read_file(regular / "leaf", 4), read_reason::directory_missing);
    check_failure(read_file(folder.path, 4), read_reason::access_denied);
}

TEST_CASE("a pipe with no writer is rejected as nonregular" * doctest::test_suite("file_read")) {
    const temporary_folder folder;
#ifdef _WIN32
    const auto path = std::filesystem::path(LR"(\\.\pipe\)") / folder.path.filename();
    const HANDLE server = CreateNamedPipeW(path.c_str(), PIPE_ACCESS_OUTBOUND, PIPE_TYPE_BYTE, 1, 0, 0, 0, nullptr);
    REQUIRE(server != INVALID_HANDLE_VALUE);
    const auto answer = read_file(path, 4);
    CloseHandle(server);
    check_failure(answer, read_reason::not_regular);
#else
    const auto path = folder.path / "pipe";
    REQUIRE(mkfifo(path.c_str(), 0600) == 0);
    check_failure(read_file(path, 4), read_reason::not_regular);
#endif
}

#ifdef _WIN32
class backup_privilege {
  public:
    backup_privilege() {
        REQUIRE(ImpersonateSelf(SecurityImpersonation) != 0);
        HANDLE token = nullptr;
        TOKEN_PRIVILEGES change{1, {{{}, SE_PRIVILEGE_ENABLED}}};
        const bool enabled = OpenThreadToken(GetCurrentThread(), TOKEN_ADJUST_PRIVILEGES, TRUE, &token) != 0 &&
                             LookupPrivilegeValueW(nullptr, L"SeBackupPrivilege", &change.Privileges[0].Luid) != 0 &&
                             AdjustTokenPrivileges(token, FALSE, &change, 0, nullptr, nullptr) != 0 &&
                             GetLastError() == ERROR_SUCCESS;
        if (token != nullptr)
            CloseHandle(token);
        if (!enabled)
            MESSAGE("this account has no backup privilege");
    }

    backup_privilege(const backup_privilege&) = delete;
    backup_privilege& operator=(const backup_privilege&) = delete;

    ~backup_privilege() { RevertToSelf(); }
};

TEST_CASE("a file that is held alone stays closed to an account that may back it up" *
          doctest::test_suite("file_read")) {
    const temporary_folder folder;
    const auto path = folder.path / "held";
    put_file(path, "data");
    const HANDLE held =
        CreateFileW(path.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(held != INVALID_HANDLE_VALUE);
    const auto answer = [&] {
        const backup_privilege privilege;
        return read_file(path, 4);
    }();
    CloseHandle(held);
    check_failure(answer, read_reason::sharing_violation);
    CHECK(std::get<read_failure>(answer).system_error == ERROR_SHARING_VIOLATION);
}

TEST_CASE("an NT path and a device name are opened as they stand" * doctest::test_suite("file_read")) {
    const temporary_folder folder;
    const auto path = std::filesystem::absolute(folder.path / "payload");
    put_file(path, "data");
    const auto bytes = read_file(std::filesystem::path(LR"(\??\)" + path.native()), 4);
    CHECK(std::holds_alternative<std::vector<std::byte>>(bytes));
    check_failure(read_file("NUL", 4), read_reason::not_regular);
}
#else
TEST_CASE("a chunk larger than one system read is cut and not refused" * doctest::test_suite("file_read")) {
    const temporary_folder folder;
    const auto path = folder.path / "payload";
    put_file(path, "data");
    const auto opened = open_read(path);
    REQUIRE(std::holds_alternative<opened_file>(opened));
    constexpr auto size = std::size_t{1} << 31U;
    void* const memory = mmap(nullptr, size, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON | MAP_NORESERVE, -1, 0);
    REQUIRE(memory != MAP_FAILED);
    const auto answer = read_chunk(std::get<opened_file>(opened), {static_cast<std::byte*>(memory), size}, 0);
    munmap(memory, size);
    const auto* count = std::get_if<std::size_t>(&answer);
    REQUIRE(count != nullptr);
    CHECK(*count == 4);
}
#endif

TEST_CASE("a changing extent reports bytes consumed or the single extra byte" * doctest::test_suite("file_read")) {
    const auto snapshot = [](std::uint64_t extent, std::string_view remaining) {
        return read_snapshot(extent, extent, [&](std::span<std::byte> chunk, std::uint64_t offset) -> chunk_result {
            const auto data = std::as_bytes(std::span(remaining)).subspan(static_cast<std::size_t>(offset));
            const auto count = std::min(data.size(), chunk.size());
            std::ranges::copy(data.first(count), chunk.begin());
            return count;
        });
    };
    check_sizes(snapshot(3, "ab"), read_reason::changed, 3, 2);
    check_sizes(snapshot(3, "abcdef"), read_reason::changed, 3, 4);
}

} // namespace
} // namespace khaoz::worlddata::files::test
