#include "worlddata/files/folder_read.hpp"
#include "worlddata/files/windows_reparse.hpp"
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
#include "worlddata/files/folder_identity_posix.hpp"
#include "worlddata/files/folder_os.hpp"

#include <fcntl.h>
#include <sys/stat.h>
#endif

namespace khaoz::worlddata::files::test {
namespace {

entry_name name_of(std::u16string_view spelling) {
    auto name = entry_name::parse(spelling);
    REQUIRE(std::holds_alternative<entry_name>(name));
    return std::get<entry_name>(std::move(name));
}

read_folder open(const std::filesystem::path& path) {
    auto folder = read_folder::open(path);
    REQUIRE(std::holds_alternative<read_folder>(folder));
    return std::get<read_folder>(std::move(folder));
}

void check_payload(const result<file_bytes>& answer, std::string_view expected) {
    const auto* payload = std::get_if<file_bytes>(&answer);
    REQUIRE(payload != nullptr);
    CHECK(std::ranges::equal(payload->bytes, std::as_bytes(std::span(expected))));
}

template <typename T> error check_reason(const result<T>& answer, io_reason reason) {
    const auto* failure = std::get_if<error>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->reason == reason);
    return *failure;
}

#ifndef _WIN32

TEST_CASE("a reused POSIX inode is distinguished by its birth time" * doctest::test_suite("folder_read")) {
    constexpr auto first = posix_identity(17, 42, {1, 10});
    constexpr auto second = posix_identity(17, 42, {1, 11});
    constexpr auto unknown = posix_identity(17, 42);
    CHECK(first != second);
    CHECK(first.file_id_high == 1'000'000'010);
    CHECK((unknown == folder_identity{17, 42, 0}));
}

TEST_CASE("POSIX identities agree by handle and name and survive rename and alias" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    const auto original = fixture.path / "before";
    const auto renamed = fixture.path / "after";
    const auto alias = fixture.path / "alias";
    REQUIRE(std::filesystem::create_directory(original));
    auto opened_parent = open_directory(fixture.path);
    const auto* parent = std::get_if<opened_file>(&opened_parent);
    REQUIRE(parent != nullptr);
    const auto descriptor = static_cast<int>(file_handle_access::get(*parent));
    const auto root = open(original);
    const auto named = read_posix_identity(descriptor, "before", operation::open_folder);
    const auto* found = std::get_if<posix_node_identity>(&named);
    REQUIRE(found != nullptr);
    CHECK(found->id == root.identity());
#ifdef __APPLE__
    struct stat facts{};
    REQUIRE(stat(original.c_str(), &facts) == 0);
    const auto seconds = facts.st_birthtimespec.tv_sec;
    const auto nanos = facts.st_birthtimespec.tv_nsec;
#else
    struct statx facts{};
    const bool known = statx(AT_FDCWD, original.c_str(), AT_SYMLINK_NOFOLLOW, STATX_BTIME, &facts) == 0 &&
                       (facts.stx_mask & STATX_BTIME) != 0;
    const auto seconds = known ? facts.stx_btime.tv_sec : 0;
    const auto nanos = known ? facts.stx_btime.tv_nsec : 0;
#endif
    CHECK(root.identity().file_id_high ==
          static_cast<std::uint64_t>(seconds) * 1'000'000'000 + static_cast<std::uint64_t>(nanos));

    std::filesystem::rename(original, renamed);
    std::filesystem::create_directory_symlink(renamed, alias);
    CHECK(open(renamed).identity() == root.identity());
    CHECK(open(alias).identity() == root.identity());
}

#endif

TEST_CASE("folder lookup accepts root aliases, internal links, mount-style links and hard links" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    const auto actual = fixture.path / "actual";
    const auto alias = fixture.path / "alias";
    std::filesystem::create_directories(actual / "..timestamp");
    std::filesystem::create_directory_symlink(actual, alias);
    put_file(actual / "..timestamp" / "payload", "contents");
    std::filesystem::create_directory_symlink("..timestamp", actual / "..data");
    std::filesystem::create_symlink(std::filesystem::path("..data") / "payload", actual / "mounted");
    std::filesystem::create_symlink(actual / "..timestamp" / "payload", actual / "absolute");
    std::filesystem::create_hard_link(actual / "..timestamp" / "payload", actual / "hard");
    std::filesystem::create_directory(actual / "nested");
    std::filesystem::create_symlink(std::filesystem::path("..") / "..data" / "payload", actual / "nested" / "up");

    const auto root = open(actual);
    const auto linked_root = open(alias);
    CHECK(root.identity() == linked_root.identity());
    CHECK(root.identity() != open(fixture.path).identity());
    check_payload(linked_root.read(std::array{name_of(u"mounted")}, {16}), "contents");
    check_payload(linked_root.read(std::array{name_of(u"absolute")}, {16}), "contents");
    check_payload(linked_root.read(std::array{name_of(u"hard")}, {16}), "contents");
    check_payload(linked_root.read(std::array{name_of(u"nested"), name_of(u"up")}, {16}), "contents");
#ifdef _WIN32
    auto alternate = (actual / "..timestamp" / "payload").native();
    if (alternate.size() >= 2 && alternate[1] == L':') {
        const auto drive = alternate.front();
        alternate.front() =
            static_cast<wchar_t>(drive >= L'a' && drive <= L'z' ? drive - L'a' + L'A' : drive - L'A' + L'a');
        std::filesystem::create_symlink(alternate, actual / "alternate-drive");
        check_payload(linked_root.read(std::array{name_of(u"alternate-drive")}, {16}), "contents");
    }
#endif
}

TEST_CASE("the confined walk refuses an escape before a nonregular outside target is opened" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    const auto world = fixture.path / "inside";
    const auto outside = fixture.path / "outside";
    std::filesystem::create_directory(world);
#ifdef _WIN32
    put_file(outside, "denied");
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    REQUIRE(ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:(D;;FR;;;WD)(A;;FA;;;WD)", SDDL_REVISION_1,
                                                                 &descriptor, nullptr));
    const auto protected_file =
        SetFileSecurityW(outside.c_str(), DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION, descriptor);
    LocalFree(descriptor);
    REQUIRE(protected_file != 0);
    std::filesystem::create_symlink(outside, world / "external");
#else
    REQUIRE(mkfifo(outside.c_str(), 0600) == 0);
    std::filesystem::create_symlink(outside, world / "external");
#endif
    std::filesystem::create_symlink(std::filesystem::path("..") / "outside", world / "escape");

    const auto folder = open(world);
    const auto direct = read_file(outside, 16);
    const auto* direct_failure = std::get_if<read_failure>(&direct);
    REQUIRE(direct_failure != nullptr);
#ifdef _WIN32
    CHECK(direct_failure->reason == read_reason::access_denied);
#else
    CHECK(direct_failure->reason == read_reason::not_regular);
#endif
    CHECK(check_reason(folder.read(std::array{name_of(u"external")}, {16}), io_reason::unsafe_path).system_error == 0);
    CHECK(check_reason(folder.read(std::array{name_of(u"escape")}, {16}), io_reason::unsafe_path).system_error == 0);
}

TEST_CASE("absolute links compare differing path spellings by entry identity" * doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    const auto root = fixture.path / "Kit" / std::filesystem::path(u"caf\u00E9");
    const auto different = fixture.path / "Elsewhere" / std::filesystem::path(u"caf\u00E9");
    std::filesystem::create_directories(root);
    std::filesystem::create_directories(different);
    put_file(root / "payload", "inside");
    put_file(different / "payload", "outside");
    const auto folder = open(root);
    const auto check_spelling = [&](const std::filesystem::path& spelling, std::u16string_view name) {
        std::filesystem::create_symlink(spelling / "payload", root / std::filesystem::path(name));
        const auto answer = folder.read(std::array{name_of(name)}, {16});
        std::error_code failure;
        if (std::filesystem::equivalent(root, spelling, failure))
            check_payload(answer, "inside");
        else
            check_reason(answer, io_reason::unsafe_path);
    };
    const auto alternate_case = fixture.path / "kit" / root.filename();
    const auto alternate_form = root.parent_path() / std::filesystem::path(u"cafe\u0301");
    for (const auto& alternate : {alternate_case, alternate_form}) {
        if (std::filesystem::create_directories(alternate))
            put_file(alternate / "payload", "outside");
    }
    check_spelling(alternate_case, u"case");
    check_spelling(alternate_form, u"normal-form");
    check_spelling(different, u"outside");
}

TEST_CASE("a forty-link chain is admitted and a forty-first link or cycle is refused" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    put_file(fixture.path / "payload", "ok");
    std::filesystem::path preceding = "payload";
    for (int index = 1; index <= 41; ++index) {
        const auto spelling = std::filesystem::path("link" + std::to_string(index));
        std::filesystem::create_symlink(preceding, fixture.path / spelling);
        preceding = spelling;
    }
    std::filesystem::create_symlink("cycle", fixture.path / "cycle");
    const auto folder = open(fixture.path);
    check_payload(folder.read(std::array{name_of(u"link40")}, {2}), "ok");
    check_reason(folder.read(std::array{name_of(u"link41")}, {2}), io_reason::unsafe_path);
    check_reason(folder.read(std::array{name_of(u"cycle")}, {2}), io_reason::unsafe_path);
}

TEST_CASE("a walk through more than sixty-four folders is refused" * doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    std::filesystem::path deep;
    for (int index = 0; index < 64; ++index)
        deep /= "d";
    std::filesystem::create_directories(fixture.path / deep / "d");
    put_file(fixture.path / deep / "payload", "ok");
    put_file(fixture.path / deep / "d" / "payload", "ok");
    std::filesystem::create_symlink(deep / "payload", fixture.path / "at-the-limit");
    std::filesystem::create_symlink(deep / "d" / "payload", fixture.path / "beyond");
    const auto folder = open(fixture.path);
    check_payload(folder.read(std::array{name_of(u"at-the-limit")}, {2}), "ok");
    check_reason(folder.read(std::array{name_of(u"beyond")}, {2}), io_reason::unsafe_path);

    std::filesystem::create_directory(fixture.path / deep / "d" / "below");
    put_file(fixture.path / deep / "d" / "below" / "payload", "ok");
    const auto from_deep_start = resolve_content_path(fixture.path, fixture.path / deep / "d", u"below/payload");
    CHECK(std::holds_alternative<std::filesystem::path>(from_deep_start));
}

#ifdef _WIN32
TEST_CASE("the root of a volume opens under both of its long names" * doctest::test_suite("folder_read")) {
    std::array<wchar_t, 50> name{};
    const auto root = std::filesystem::temp_directory_path().root_path();
    REQUIRE(GetVolumeNameForVolumeMountPointW(root.c_str(), name.data(), static_cast<DWORD>(name.size())) != 0);
    const std::wstring volume(name.data());
    const auto expected = open(root).identity();
    CHECK(open(volume).identity() == expected);
    CHECK(open(LR"(\??\)" + volume.substr(4)).identity() == expected);
}
#endif

TEST_CASE("a dangling leaf link preserves the original requested parent diagnosis" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    std::filesystem::create_symlink(std::filesystem::path("missing-parent") / "missing-file",
                                    fixture.path / "dangling");
    const auto folder = open(fixture.path);
    check_reason(folder.read(std::array{name_of(u"dangling")}, {16}), io_reason::file_missing);
    check_reason(folder.read(std::array{name_of(u"missing-parent"), name_of(u"missing-file")}, {16}),
                 io_reason::directory_missing);
}

TEST_CASE("content resolution returns the real path and keeps parent steps under the selected root" *
          doctest::test_suite("folder_read")) {
    const temporary_folder fixture;
    const auto root = fixture.path / "root";
    const auto world = root / "world";
    std::filesystem::create_directories(world);
    put_file(root / "catalog", "ok");
    std::filesystem::create_symlink("catalog", root / "alias");
    const auto content = resolve_content_path(root, world, u"../alias");
    REQUIRE(std::holds_alternative<std::filesystem::path>(content));
    CHECK(std::get<std::filesystem::path>(content) == std::filesystem::canonical(root / "catalog"));
    const auto world_alias = fixture.path / "world-alias";
    std::filesystem::create_directory_symlink(world, world_alias);
    const auto aliased = resolve_content_path(root, world_alias, u"../alias");
    REQUIRE(std::holds_alternative<std::filesystem::path>(aliased));
    CHECK(std::get<std::filesystem::path>(aliased) == std::get<std::filesystem::path>(content));
    const auto at_root = resolve_content_path(root, root, u"alias");
    REQUIRE(std::holds_alternative<std::filesystem::path>(at_root));
    CHECK(std::get<std::filesystem::path>(at_root) == std::get<std::filesystem::path>(content));
    check_reason(resolve_content_path(world, world, u"../alias"), io_reason::unsafe_path);
    check_reason(resolve_content_path(world, world, u"../missing"), io_reason::unsafe_path);
    check_reason(resolve_content_path(root, world, u"missing"), io_reason::file_missing);
    check_reason(resolve_content_path(root, world, u"/catalog"), io_reason::unsafe_path);
    check_reason(resolve_content_path(root, world, u"..\\catalog"), io_reason::unsafe_path);
    check_reason(resolve_content_path(root, fixture.path, u"root/catalog"), io_reason::unsafe_path);
    check_reason(resolve_content_path(root, world, u"../catalog/"), io_reason::directory_missing);
#ifdef __linux__
    put_file(root / "\xff", "ok");
    std::filesystem::create_symlink("\xff", root / "unspellable");
    check_reason(resolve_content_path(root, world, u"../unspellable"), io_reason::unsafe_path);
#endif
}

TEST_CASE("only name-surrogate reparse tags redirect the Windows folder walk" * doctest::test_suite("folder_read")) {
    CHECK(windows_name_surrogate(0xA000000CU));
    CHECK(windows_name_surrogate(0xA0000003U));
    CHECK(windows_name_surrogate(0xE0200078U));
    CHECK_FALSE(windows_name_surrogate(0x9000001AU));
    CHECK_FALSE(windows_name_surrogate(0x80000013U));
    CHECK_FALSE(windows_name_surrogate(0x80000017U));
}

TEST_CASE("entry names cannot address devices, streams or another path component" *
          doctest::test_suite("folder_read")) {
    REQUIRE(std::holds_alternative<entry_name>(entry_name::parse(u"console.json")));
    check_reason(entry_name::parse(u"nul.txt"), io_reason::unsafe_path);
    check_reason(entry_name::parse(u"COM\u00B9 .json"), io_reason::unsafe_path);
    check_reason(entry_name::parse(u"valid:stream"), io_reason::unsafe_path);
    check_reason(entry_name::parse(u".."), io_reason::unsafe_path);
    check_reason(entry_name::parse(u"folder/file"), io_reason::unsafe_path);
}

} // namespace
} // namespace khaoz::worlddata::files::test
