#include "worlddata/files/file_snapshot.hpp"
#include "worlddata_file_fixture.hpp"

#include <doctest/doctest.h>
#include <ostream>

#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
#else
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
