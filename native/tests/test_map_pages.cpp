#include "map_page_trace.hpp"
#include "map_test_folder.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/map/surface_ranges.hpp"

#include <doctest/doctest.h>

#include <limits>

#include <array>
#include <filesystem>
#include <fstream>
#include <limits>
#include <map>
#include <ostream>
#include <stdexcept>

#ifndef _WIN32
#include <sys/stat.h>
#endif

namespace {

using namespace khaoz::worlddata::map;
using map_page_trace::name;
using map_trace::long_path;
using map_trace::scratch_folder;
namespace fs = std::filesystem;

void compare_trace(const char* fixture, const std::string& text) {
    if (const auto output = map_trace::environment("KE_MAP_PAGES_OUTPUT")) {
        const auto path = fs::path(*output) / fixture;
        std::ofstream file(path, std::ios::binary);
        REQUIRE(file.is_open());
        file << text;
        REQUIRE(static_cast<bool>(file));
        return;
    }
    std::ifstream file(fs::path("fixtures/map") / fixture, std::ios::binary);
    REQUIRE(file.is_open());
    std::size_t pos = 0;
    for (std::string reference; std::getline(file, reference);) {
        if (reference.ends_with('\r'))
            reference.pop_back();
        const auto end = text.find('\n', pos);
        REQUIRE(end != std::string::npos);
        CAPTURE(reference.substr(0, reference.find('\t')));
        CHECK(std::string_view(text).substr(pos, end - pos) == reference);
        pos = end + 1;
    }
    CHECK(pos == text.size());
}

class restore_working_folder {
  public:
    ~restore_working_folder() {
        std::error_code error;
        fs::current_path(previous_, error);
    }

  private:
    const fs::path previous_ = fs::current_path();
};

const surface_storage_failure& failed(const surface_file_read& result, surface_patch_status status) {
    const auto* failure = std::get_if<surface_storage_failure>(&result);
    REQUIRE(failure != nullptr);
    CHECK(failure->status == status);
    return *failure;
}

const refusal& require_detail(const std::optional<refusal>& detail) {
    if (detail)
        return *detail;
    throw std::runtime_error("expected a structured refusal");
}

TEST_SUITE("map_pages") {

    TEST_CASE("directory and index page answers match the managed traces" * doctest::test_suite("map_page_seeds")) {
        compare_trace("pages.tsv", map_page_trace::page_groups());
    }

    TEST_CASE("page closure refuses a late duplicate in a near-limit object") {
        constexpr std::string_view alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        constexpr std::size_t distinct = 131'070;
        std::string bytes = "{";
        bytes.reserve(max_surface_page_bytes);
        for (std::size_t i = 0; i < distinct; ++i) {
            bytes += '"';
            bytes += alphabet[i >> 12U];
            bytes += alphabet[(i >> 6U) & 63U];
            bytes += alphabet[i & 63U];
            bytes += "\":0,";
        }
        bytes += R"("AAA":0})";
        REQUIRE(bytes.size() == max_surface_page_bytes - 7);

        const auto result = decode_surface_directory(bytes, {"s", {0, 0, 1, 1}, name(0)});
        const auto* error = std::get_if<refusal>(&result);
        REQUIRE(error != nullptr);
        CHECK(error->reason == refusal_reason::schema_member_duplicate);
        CHECK(error->field_path().view() == "$.AAA");
    }

    TEST_CASE("lookup order and sparse knowledge match the managed traces") {
        compare_trace("page-questions.tsv", map_page_trace::question_groups());
    }

    TEST_CASE("manifest overlap retains both original indices of the first sorted pair") {
        const std::array<std::string_view, 1> surfaces{"s"};
        constexpr auto edge = std::numeric_limits<std::int64_t>::max();
        const auto result = surface_storage_index::make(
            {
                {"s", {edge - 4, 3, edge, 4}, name(0)},
                {"s", {edge - 5, 4, edge, 5}, name(1)},
                {"s", {edge - 5, 1, edge - 1, 5}, name(2)},
                {"s", {edge - 10, 2, edge - 6, 6}, name(3)},
            },
            surfaces);
        const auto* problem = std::get_if<refusal>(&result);
        REQUIRE(problem != nullptr);
        CHECK(problem->reason == refusal_reason::storage_directory_pages_overlap);
        CHECK(problem->has(refusal_field::index));
        CHECK(problem->has(refusal_field::other_index));
        CHECK(problem->index() == 2);
        CHECK(problem->other_index() == 0);
    }

    TEST_CASE("manifest mismatches are validated before overlaps and duplicate keys retain the second page digest") {
        const std::array<std::string_view, 1> surfaces{"s"};
        const surface_slot_rect bounds{0, 0, 2, 2};
        const auto invalid = surface_storage_index::make(
            {
                {"s", bounds, name(0)},
                {"s", bounds, name(1)},
                {"z", bounds, name(2)},
            },
            surfaces);
        const auto* missing = std::get_if<refusal>(&invalid);
        REQUIRE(missing != nullptr);
        CHECK(missing->reason == refusal_reason::reference_missing);
        CHECK(missing->expected_hash().view() == name(2));

        surface_index_entry entry{};
        entry.key = {"s", 0, 0};
        const auto duplicate = surface_storage_index::make(
            {}, surfaces, {}, {{name(1), "s", bounds, {entry}}, {name(2), "s", bounds, {entry}}});
        const auto* collision = std::get_if<refusal>(&duplicate);
        REQUIRE(collision != nullptr);
        CHECK(collision->reason == refusal_reason::identity_duplicate);
        CHECK(collision->expected_hash().view() == name(2));
        CHECK(collision->patch().surface_id.view() == "s");
    }

    TEST_CASE("manifest directory references are checked before they can index a surface") {
        struct sample {
            directory_page_ref page;
            refusal_reason reason;
            std::string_view field;
        };
        const std::array<std::string_view, 1> surfaces{"s"};
        const std::array cases{
            sample{{"\xe2\x80\x87", {0, 0, 1, 1}, name(0)}, refusal_reason::schema_value_required, "$.surfaceId"},
            sample{{"s", {0, 0, 1, 0}, name(0)}, refusal_reason::bounds_invalid, "$.covers"},
            sample{{"s", {0, 0, 1, 1}, "../x"}, refusal_reason::digest_malformed, "sha256"},
        };
        for (const auto& value : cases) {
            const auto result = surface_storage_index::make({value.page}, surfaces);
            const auto* error = std::get_if<refusal>(&result);
            REQUIRE(error != nullptr);
            CHECK(error->reason == value.reason);
            CHECK(error->field_path().view() == value.field);
        }
    }

    TEST_CASE("a partial resident index page does not prove an omitted patch empty") {
        const std::array<std::string_view, 1> surfaces{"s"};
        const surface_slot_rect bounds{0, 0, 2, 1};
        const std::string directory_hash = name(0), index_hash = name(1);
        surface_index_entry entry{};
        entry.key = {"s", 0, 0};
        for (const auto declared : {1, 2}) {
            CAPTURE(declared);
            const auto result =
                surface_storage_index::make({{"s", bounds, directory_hash}}, surfaces,
                                            {{directory_hash, "s", bounds, {{bounds, index_hash, declared}}}},
                                            {{index_hash, "s", bounds, {entry}}});
            REQUIRE(std::holds_alternative<surface_storage_index>(result));
            const auto& index = std::get<surface_storage_index>(result);
            CHECK(index.status_of({"s", 1, 0}) ==
                  (declared == 1 ? surface_patch_status::known_empty : surface_patch_status::unloaded));
        }
    }

    TEST_CASE("limits account for visits, reads, ranges and metadata independently before the work") {
        surface_page_budget budget(1);
        CHECK_FALSE(budget.before_visit());
        CHECK_FALSE(budget.before_read());
        const auto visit = budget.before_visit();
        const auto attempt = budget.before_read();
        CHECK(require_detail(visit).actual_count() == 2);
        CHECK(require_detail(attempt).actual_count() == 2);
        for (std::int64_t i = 0; i < surface_page_budget::ceiling(1); ++i) {
            REQUIRE_FALSE(budget.before_range());
            REQUIRE_FALSE(budget.before_metadata());
        }
        const auto range = budget.before_range();
        const auto metadata = budget.before_metadata();
        CHECK(require_detail(range).budget().view() == "MaxPageRangeOperations");
        CHECK(require_detail(metadata).budget().view() == "MaxPageMetadataChecks");
        CHECK(require_detail(range).actual_count() == 1026);
        CHECK(require_detail(metadata).actual_count() == 1026);
        CHECK(budget.ranges() == 1025);
        CHECK(budget.metadata() == 1025);
    }

    TEST_CASE("memory reads reject malicious names, bad lengths, growth and unverified content") {
        const auto digest = map_page_trace::hash("abc");
        const auto wrong = name(1);
        const std::string contents = "abc";
        const std::string too_long(max_surface_page_bytes + 1, 'x');
        const auto bytes = std::as_bytes(std::span(contents));
        constexpr auto kind = surface_file_kind::patch;
        const auto verify = [&](std::span<const std::byte> payload, std::string_view requested,
                                std::optional<std::int64_t> initial = {}) {
            const std::array files{surface_memory_file{kind, requested, payload, initial}};
            return surface_memory_source(files).read(kind, requested);
        };
        CHECK(std::holds_alternative<std::vector<std::byte>>(verify(bytes, digest)));
        const auto boundary = std::string_view(too_long).substr(0, max_surface_page_bytes);
        CHECK(std::holds_alternative<std::vector<std::byte>>(
            verify(std::as_bytes(std::span(boundary)), map_page_trace::hash(boundary))));
        const auto bad_name = verify(bytes, "../surface");
        CHECK(require_detail(failed(bad_name, surface_patch_status::corrupt).detail).reason ==
              refusal_reason::digest_malformed);
        const auto empty = verify({}, digest);
        CHECK(require_detail(failed(empty, surface_patch_status::corrupt).detail).reason ==
              refusal_reason::value_outside_range);
        const auto oversized = verify(std::as_bytes(std::span(too_long)), digest);
        CHECK(require_detail(failed(oversized, surface_patch_status::corrupt).detail).reason ==
              refusal_reason::work_capacity_exceeded);
        const auto growth = verify(bytes, digest, 2);
        const auto& changed = require_detail(failed(growth, surface_patch_status::corrupt).detail);
        CHECK(changed.reason == refusal_reason::storage_read_changed);
        CHECK(changed.expected_byte_count() == 2);
        CHECK(changed.actual_byte_count() == 3);
        CHECK_FALSE(changed.has(refusal_field::actual_hash));
        const auto shrunk = verify(bytes, digest, 4);
        CHECK_FALSE(failed(shrunk, surface_patch_status::corrupt).detail);
        const auto mismatch = verify(bytes, wrong);
        const auto& problem = require_detail(failed(mismatch, surface_patch_status::corrupt).detail);
        CHECK(problem.reason == refusal_reason::digest_mismatch);
        CHECK(problem.actual_hash().view() == digest);
        CHECK(problem.expected_hash().view() == wrong);
        const auto absent = surface_memory_source({}).read(kind, digest);
        CHECK_FALSE(failed(absent, surface_patch_status::missing).detail);
    }

    TEST_CASE("folder reads require UTF-8 paths and regular digest files in the correct folders") {
        const scratch_folder temp;
        const auto root = temp.path / fs::path(u8"map-\u65e5");
        const auto root_utf8 = root.u8string();
        const std::string root_text(root_utf8.begin(), root_utf8.end());
        const surface_folder_source source(root_text);
        const std::string digest = map_page_trace::hash("abc");
        const auto base = root / "tiles" / "surfaces";
        const auto file = digest + ".json";

        CHECK_FALSE(failed(source.read(surface_file_kind::directory, digest), surface_patch_status::missing).detail);
        const auto write = [&](const fs::path& box) {
            fs::create_directories(box);
            std::ofstream(box / file, std::ios::binary) << "abc";
        };
        write(base / "d");
        write(base / "i");
        write(base / "p" / digest.substr(0, 2));
        CHECK(std::holds_alternative<std::vector<std::byte>>(source.read(surface_file_kind::directory, digest)));
        CHECK(std::holds_alternative<std::vector<std::byte>>(source.read(surface_file_kind::index, digest)));
        CHECK(std::holds_alternative<std::vector<std::byte>>(source.read(surface_file_kind::patch, digest)));

        const auto corrupt = [&] {
            CHECK_FALSE(
                failed(source.read(surface_file_kind::directory, digest), surface_patch_status::corrupt).detail);
        };
        fs::remove(base / "d" / file);
        fs::create_directory(base / "d" / file);
        corrupt();
#ifndef _WIN32
        // Links are followed, as C# follows them. Only a regular file at the end is read, and nothing waits for one.
        const auto link = [&](const fs::path& target) {
            fs::remove(base / "d" / file);
            fs::create_symlink(target, base / "d" / file);
        };
        link(base / "i" / file);
        CHECK(std::holds_alternative<std::vector<std::byte>>(source.read(surface_file_kind::directory, digest)));
        link(base / "i");
        corrupt();
        const auto pipe = temp.path / "pipe";
        REQUIRE(mkfifo(pipe.c_str(), 0600) == 0);
        link(pipe);
        corrupt();
        fs::remove(base / "d" / file);
        REQUIRE(mkfifo((base / "d" / file).c_str(), 0600) == 0);
        corrupt();
#endif
        fs::remove_all(base / "d");
        std::ofstream(base / "d", std::ios::binary) << "abc";
        CHECK_FALSE(failed(source.read(surface_file_kind::directory, digest), surface_patch_status::missing).detail);
    }

    TEST_CASE("folder roots resolve before the source opens a digest file") {
        const scratch_folder temp;
        const auto root = temp.path / "map";
        const auto digest = map_page_trace::hash("abc");
        const auto box = root / "tiles" / "surfaces" / "d";
        const auto filename = digest + ".json";
        fs::create_directories(box);
        std::ofstream(box / filename, std::ios::binary) << "abc";

        std::ifstream fixture("fixtures/map/storage-roots.tsv");
        REQUIRE(fixture.is_open());
        std::map<std::string, std::string, std::less<>> expected;
        for (std::string scenario, status; fixture >> scenario;) {
            REQUIRE(static_cast<bool>(fixture >> status));
            expected.emplace(scenario, status);
        }

        const auto utf8 = [](const fs::path& path) {
            const auto value = path.u8string();
            return std::string(value.begin(), value.end());
        };
        const auto check = [&](std::string_view scenario, const surface_folder_source& source) {
            CAPTURE(scenario);
            const auto row = expected.find(scenario);
            REQUIRE(row != expected.end());
            const auto result = source.read(surface_file_kind::directory, digest);
            if (row->second == "Present") {
                CHECK(std::holds_alternative<std::vector<std::byte>>(result));
                return;
            }
            REQUIRE((row->second == "Missing" || row->second == "Corrupt"));
            const auto status =
                row->second == "Missing" ? surface_patch_status::missing : surface_patch_status::corrupt;
            CHECK_FALSE(failed(result, status).detail);
        };

        check("missing-root", surface_folder_source(utf8(temp.path / "missing")));
        check("empty-root", surface_folder_source(""));
        check("missing-parent", surface_folder_source(utf8(temp.path / "missing" / ".." / "map")));
        {
            const restore_working_folder restore;
            fs::current_path(temp.path);
            const surface_folder_source source("map");
            fs::current_path(root / "tiles");
            check("relative-after-chdir", source);
        }

#ifdef _WIN32
        check("ordinary-drive", surface_folder_source(utf8(root)));
        check("trailing-dots", surface_folder_source(utf8(root) + "..."));
        check("trailing-spaces", surface_folder_source(utf8(root) + "   "));
        check("extended-slash", surface_folder_source(R"(\\?\)" + utf8(temp.path) + "/map"));
        check("extended-dotdot", surface_folder_source(R"(\\?\)" + utf8(temp.path / "missing" / ".." / "map")));
        const auto& native = root.native();
        if (native.size() > 2 && native[1] == L':') {
            const fs::path share(LR"(\\localhost\)" + native.substr(0, 1) + L'$' + native.substr(2));
            std::error_code error;
            if (fs::is_regular_file(share / "tiles" / "surfaces" / "d" / filename, error))
                check("unc-share", surface_folder_source(utf8(share)));
        }
#else
        const auto leaf = temp.path / "other" / "leaf";
        fs::create_directories(leaf);
        fs::create_directory_symlink(leaf, temp.path / "link");
        check("symlink-parent", surface_folder_source(utf8(temp.path / "link" / ".." / "map")));
#endif
    }

    TEST_CASE("a folder root past the Windows path limit is read") {
        const scratch_folder temp;
        const auto root = temp.path / std::string(120, 'a') / std::string(120, 'b') / std::string(40, 'c');
        const std::string digest = map_page_trace::hash("abc");
        const auto box = long_path(root / "tiles" / "surfaces" / "d");
        fs::create_directories(box);
        std::ofstream(box / (digest + ".json"), std::ios::binary) << "abc";
        const auto utf8 = root.u8string();
        REQUIRE(utf8.size() > 260);
        const surface_folder_source source(std::string(utf8.begin(), utf8.end()));
        CHECK(std::holds_alternative<std::vector<std::byte>>(source.read(surface_file_kind::directory, digest)));
    }

} // TEST_SUITE
} // namespace

TEST_CASE("outer patch slots accept representable cells and refuse overflowing edges" *
          doctest::test_suite("map_pages")) {
    using namespace khaoz::worlddata::map;
    constexpr auto low = std::numeric_limits<std::int64_t>::min();
    constexpr auto high = std::numeric_limits<std::int64_t>::max();
    constexpr auto first = low / slot_cells_per_side;
    constexpr auto last = high / slot_cells_per_side;
    struct edge_case {
        std::int64_t slot;
        std::int32_t offset;
        std::int32_t extent;
        exact_status status;
        std::int64_t start;
        std::int64_t end;
    };
    constexpr edge_case cases[]{
        {first, 0, 1, exact_status::ok, low, low + 1},   {first - 1, 63, 1, exact_status::overflow, 0, 0},
        {last, 62, 1, exact_status::ok, high - 1, high}, {last, 63, 1, exact_status::overflow, 0, 0},
        {last + 1, 0, 1, exact_status::overflow, 0, 0},
    };
    for (const auto& row : cases) {
        CAPTURE(row.slot);
        CAPTURE(row.offset);
        surface_patch_view patch{};
        patch.key = {"floor", row.slot, row.slot};
        patch.rectangle = {row.offset, row.offset, row.extent, row.extent};
        surface_slot_rect rectangle{};
        CHECK(patch_cells(patch, rectangle) == row.status);
        if (row.status == exact_status::ok) {
            CHECK(rectangle.min_x == row.start);
            CHECK(rectangle.min_z == row.start);
            CHECK(rectangle.max_x == row.end);
            CHECK(rectangle.max_z == row.end);
        }
    }
}
