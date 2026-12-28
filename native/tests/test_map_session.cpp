#include "map_open_folder.hpp"
#include "map_page_trace.hpp"
#include "map_root_trace.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/resident_pages.hpp"
#include "worlddata/map/scoped_acquisition.hpp"
#include "worlddata/map/surface_incidence.hpp"
#include "worlddata/map/surface_scope.hpp"
#include "worlddata/map/surface_session.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <cstdint>
#include <filesystem>
#include <map>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

std::vector<std::string> split(std::string_view text, char separator) {
    std::vector<std::string> parts;
    for (std::size_t start = 0;;) {
        const auto end = text.find(separator, start);
        parts.emplace_back(text.substr(start, end - start));
        if (end == std::string_view::npos)
            return parts;
        start = end + 1;
    }
}

template <typename Number> Number number_of(std::string_view text) {
    Number value{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(error == std::errc());
    REQUIRE(end == text.data() + text.size());
    return value;
}

template <typename Number> std::vector<Number> numbers_of(std::string_view text) {
    std::vector<Number> values;
    if (!text.empty())
        for (const auto& part : split(text, ','))
            values.push_back(number_of<Number>(part));
    return values;
}

std::string from_hex(std::string_view text) {
    std::string bytes;
    for (std::size_t i = 0; i < text.size(); i += 2) {
        unsigned value = 0;
        std::from_chars(text.data() + i, text.data() + i + 2, value, 16);
        bytes.push_back(static_cast<char>(value));
    }
    return bytes;
}

std::string to_hex(std::string_view bytes) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string text;
    for (const auto byte : bytes) {
        const auto value = static_cast<unsigned char>(byte);
        text.push_back(digits[value >> 4U]);
        text.push_back(digits[value & 15U]);
    }
    return text;
}

/// A scope of the trace with what it refers to.
struct scope_text {
    explicit scope_text(std::span<const std::string> fields) {
        const auto frame = numbers_of<std::int32_t>(fields[0]);
        const auto corners = numbers_of<std::int32_t>(fields[1]);
        const auto single = [](std::int32_t bits) { return std::bit_cast<float>(bits); };
        const auto height = [&](const std::string& text) -> std::optional<float> {
            return text == "-" ? std::nullopt : std::optional(single(number_of<std::int32_t>(text)));
        };
        for (const auto role : numbers_of<std::int32_t>(fields[4]))
            roles.push_back(static_cast<surface_role>(role));
        if (fields[5] != "-") {
            if (!fields[5].empty())
                for (const auto& id : split(fields[5], ','))
                    ids.push_back(from_hex(std::string_view(id).substr(1)));
            views.assign(ids.begin(), ids.end());
            value.space_ids = views;
        }
        const auto limits = numbers_of<std::int32_t>(fields[6]);
        value.frame = {static_cast<std::int16_t>(frame[0]), static_cast<std::int16_t>(frame[1])};
        value.minimum = {single(corners[0]), single(corners[1])};
        value.maximum = {single(corners[2]), single(corners[3])};
        value.min_y = height(fields[2]);
        value.max_y = height(fields[3]);
        value.roles = roles;
        value.limits = {limits[0], limits[1], limits[2], limits[3], limits[4], limits[5], {}};
        if (fields[7] != "-") {
            const auto reads = numbers_of<std::int32_t>(fields[7]);
            value.limits.refinement = {reads[0], reads[1], reads[2], reads[3], reads[4], reads[5]};
        }
    }
    scope_text(const scope_text&) = delete;
    scope_text& operator=(const scope_text&) = delete;

    std::vector<surface_role> roles;
    std::vector<std::string> ids;
    std::vector<std::string_view> views;
    space_scope value;
};

std::vector<fs::path> files_of(const fs::path& folder, char kind) {
    std::vector<fs::path> files;
    for (const auto& entry : fs::recursive_directory_iterator(folder / "tiles/surfaces" / std::string(1, kind)))
        if (entry.is_regular_file())
            files.push_back(entry.path());
    std::ranges::sort(files, {}, [](const fs::path& path) { return path.filename().string(); });
    return files;
}

std::string replaced(std::string text, std::string_view before, std::string_view after, bool all) {
    auto at = text.find(before);
    REQUIRE(at != std::string::npos);
    for (; at != std::string::npos; at = all ? text.find(before, at + after.size()) : std::string::npos)
        text.replace(at, before.size(), after);
    return text;
}

std::string save_beside(const fs::path& file, std::string_view text) {
    auto name = khaoz::worlddata::tiles::digest_hex(
        khaoz::worlddata::sha256(std::as_bytes(std::span(text.data(), text.size()))));
    write_bytes(file.parent_path() / (name + ".json"), text);
    return name;
}

// A changed index page gets a new name, and so do its directory page and the entry in the manifest.
void rewrite(const fs::path& folder, std::string_view before, std::string_view after, const fs::path& index) {
    const auto old = index.stem().string();
    const auto name = save_beside(index, replaced(bytes_of(index), before, after, false));
    const auto directories = files_of(folder, 'd');
    const auto directory = std::ranges::find_if(
        directories, [&](const fs::path& file) { return bytes_of(file).find(old) != std::string::npos; });
    REQUIRE(directory != directories.end());
    const auto new_directory = save_beside(*directory, replaced(bytes_of(*directory), old, name, true));
    const auto manifest = folder / "map.json";
    write_bytes(manifest, replaced(bytes_of(manifest), directory->stem().string(), new_directory, true));
    fs::remove(index);
    fs::remove(*directory);
}

void damage(const fs::path& folder, std::string_view damages) {
    for (const auto& text : split(damages, ' ')) {
        const auto parts = split(text, '~');
        const auto kind = parts[0][1];
        // An earlier damage can have taken a file away.
        const auto file_at = [&](std::string_view place) {
            const auto files = files_of(folder, kind);
            return files[number_of<std::size_t>(place) % files.size()];
        };
        const auto file = file_at(std::string_view(parts[0]).substr(2));
        auto bytes = bytes_of(file);
        switch (parts[0][0]) {
        case 'm':
            fs::remove(file);
            break;
        case 'b': {
            auto& byte = bytes[number_of<std::size_t>(parts[1]) % bytes.size()];
            byte = static_cast<char>(static_cast<unsigned char>(byte) ^ 1U);
            write_bytes(file, bytes);
            break;
        }
        case 't':
            write_bytes(file, std::string_view(bytes).substr(0, number_of<std::size_t>(parts[1])));
            break;
        case 's':
            write_bytes(file, bytes_of(file_at(parts[1])));
            break;
        case 'e':
            rewrite(folder, parts[1], parts[2], file);
            break;
        default:
            FAIL("unknown damage " << text);
        }
    }
}

std::string shown(patch_key_view key) {
    return std::string(key.surface_id)
        .append(",")
        .append(std::to_string(key.slot_x))
        .append(",")
        .append(std::to_string(key.slot_z));
}

std::string shown(const patch_answer& read) {
    auto text = shown(read.key.view()).append("=").append(std::to_string(static_cast<int>(read.status)));
    if (!read.semantic_sha256.empty())
        text.append("/").append(read.semantic_sha256, 0, 12);
    if (read.patch) {
        const auto digest = surface_patch_digest(*read.patch);
        text.append("/").append(khaoz::worlddata::tiles::digest_hex(*std::get_if<khaoz::worlddata::digest256>(&digest)),
                                0, 12);
    } else if (read.finding) {
        text.append("/").append(map_page_trace::failure(*read.finding));
    } else if (!read.semantic_sha256.empty()) {
        text.append("/E");
    }
    return text;
}

std::string shown(const refusal& limit, char separator) {
    std::string text(limit.budget().view());
    text.append(1, separator).append(std::to_string(limit.actual_count()));
    return text.append(1, separator).append(std::to_string(limit.limit()));
}

template <typename Row, typename Show> std::string joined(const Row& rows, Show show) {
    std::string text;
    for (const auto& row : rows)
        text.append(text.empty() ? "" : " ").append(show(row));
    return text;
}

template <typename Result, typename Show> std::string exact(const lattice_result<Result>& answer, Show show) {
    if (std::holds_alternative<exact_status>(answer))
        return "overflow";
    if (const auto* limit = std::get_if<refusal>(&answer))
        return "limit|" + shown(*limit, '|');
    return show(*std::get_if<Result>(&answer));
}

std::string shown(const found_patches& found, std::int32_t pages) {
    const auto patch = [](const patch_answer& read) { return shown(read); };
    const auto range = [](const covered_slots& free) {
        const auto& [min_x, min_z, max_x, max_z] = free.slots;
        return free.surface_id + ":" + std::to_string(min_x) + "," + std::to_string(min_z) + "," +
               std::to_string(max_x) + "," + std::to_string(max_z);
    };
    return std::to_string(static_cast<int>(found.status)) + "|" + std::to_string(pages) + "|" +
           (found.capacity ? shown(*found.capacity, ',') : "-") + "|" + joined(found.patches, patch) + "|" +
           joined(found.known_empty, range) + "|" + joined(found.unavailable, patch);
}

std::string read_row(surface_session& session, const surface_page_key& key) {
    const auto before = session.pages_read();
    const auto answer = session.read(key.view());
    return exact(answer, [&](const patch_answer& read) {
        const auto records = session.incidents(key.view());
        const auto record = [](const surface_incident_record& row) { return row.id + "@" + shown(row.anchor.view()); };
        return shown(read) + "|" + std::to_string(session.pages_read() - before) + "|" +
               (records ? joined(*records, record) : "-");
    });
}

std::vector<std::string> answer(const open_map& map, const scope_text& scope, std::string_view reads) {
    std::vector<std::string> rows;
    for (int pass = 0; pass < 2; ++pass) {
        auto opened = surface_session::open(map.lease(), scope.value);
        REQUIRE(std::holds_alternative<std::unique_ptr<surface_session>>(opened));
        auto& session = **std::get_if<std::unique_ptr<surface_session>>(&opened);
        const auto found = session.find();
        rows.push_back("find" + std::to_string(pass) + "|" +
                       exact(found, [&](const found_patches& result) { return shown(result, session.pages_read()); }));
        if (pass == 0 && reads != "-")
            for (const auto& text : split(reads, ' ')) {
                const auto parts = split(text, ',');
                rows.push_back("read|" + read_row(session, {parts[0], number_of<std::int64_t>(parts[1]),
                                                            number_of<std::int64_t>(parts[2])}));
            }
        rows.push_back("end|" + std::to_string(session.pages_read()) + "|" +
                       joined(session.reserved(), [](const surface_page_key& key) { return shown(key.view()); }));
    }
    return rows;
}

std::string refused_scope(const refusal& error) {
    const auto text = [](const refusal_text& value) { return std::string(value.view()); };
    const auto number = [](double value) { return std::to_string(std::bit_cast<std::int64_t>(value)); };
    const auto given = [&](refusal_field field, const std::string& value) {
        return error.has(field) ? value : std::string("-");
    };
    return "E|" + std::to_string(static_cast<int>(error.reason)) + "|" + text(error.field_path()) + "|" +
           given(refusal_field::actual_number, number(error.actual_number())) + "|" +
           given(refusal_field::minimum_number, number(error.minimum_number())) + "|" +
           given(refusal_field::actual_integer, std::to_string(error.actual_integer())) + "|" +
           given(refusal_field::minimum_integer, std::to_string(error.minimum_integer())) + "|" +
           given(refusal_field::enum_type, text(error.enum_type())) + "|" +
           given(refusal_field::actual_text, to_hex(error.actual_text().view()));
}

std::vector<std::string> lines_of(const fs::path& path) {
    auto lines = split(bytes_of(path), '\n');
    if (!lines.empty() && lines.back().empty())
        lines.pop_back();
    return lines;
}

using folder_files = std::map<fs::path, std::string>;

/// The files of one of the maps by their place in its folder.
folder_files files_of_map(std::string_view name) {
    folder_files files;
    if (name == "dense") {
        for (const auto& line : lines_of("fixtures/map/session-folder.tsv")) {
            const auto tab = line.find('\t');
            files.emplace(line.substr(0, tab), line.substr(tab + 1));
        }
        return files;
    }
    const auto folder = fs::path("fixtures/map/maps") / name / "tiled";
    for (const auto& entry : fs::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            files.emplace(fs::relative(entry.path(), folder), bytes_of(entry.path()));
    return files;
}

/// Brings the folder to these files, writing only what differs.
void restore(const fs::path& folder, folder_files wanted) {
    fs::create_directories(folder);
    std::vector<fs::path> present;
    for (const auto& entry : fs::recursive_directory_iterator(folder))
        if (entry.is_regular_file())
            present.push_back(entry.path());
    for (const auto& file : present) {
        const auto found = wanted.find(fs::relative(file, folder));
        if (found == wanted.end())
            fs::remove(file);
        else if (bytes_of(file) == found->second)
            wanted.erase(found);
    }
    for (const auto& [name, bytes] : wanted) {
        fs::create_directories((folder / name).parent_path());
        write_bytes(folder / name, bytes);
    }
}

/// A map of the questions, brought into its folder or as the bytes of one file.
struct asked_map {
    std::string name;
    fs::path folder;
    folder_files files;
    std::string document;

    asked_map(std::string_view asked, const fs::path& work) : name(asked) {
        constexpr std::string_view one_file = "-file";
        if (name.ends_with(one_file)) {
            const auto whole = name.substr(0, name.size() - one_file.size());
            document = whole == "dense" ? bytes_of("fixtures/map/session-document.json")
                                        : bytes_of(fs::path("fixtures/map/maps") / whole / "whole.json");
            return;
        }
        folder = work / name;
        files = files_of_map(name);
        restore(folder, files);
    }

    [[nodiscard]] std::unique_ptr<open_map> open() const {
        return opened(files.empty() ? open_map::from_memory(document) : open_map::from_folder(text_of(folder)));
    }
};

using index_rows = std::map<surface_page_key, surface_index_entry, surface_detail::key_less>;

void add_rows(const directory_content& directory, index_rows& rows) {
    for (const auto& cell : directory.indexes) {
        // The pages were read before, so nobody asks for a file.
        const auto page = cell->get([]() -> std::variant<index_cell::content, bool> { return false; });
        REQUIRE(std::holds_alternative<index_cell::content>(page));
        for (const auto& entry : (*std::get_if<index_cell::content>(&page))->entries)
            CHECK(rows.emplace(entry.key, entry).second);
    }
}

std::shared_ptr<const resident_pages> resident_of(const open_map& map) {
    auto pages = resident_pages_of(map.lease().picture());
    REQUIRE(std::holds_alternative<std::shared_ptr<const resident_pages>>(pages));
    return std::move(*std::get_if<std::shared_ptr<const resident_pages>>(&pages));
}

std::string shown_beside(const surface_index_entry& entry) {
    const auto record = [](const surface_incident_record& row) { return row.id + "@" + shown(row.anchor.view()); };
    return shown(entry.key.view()) + "=" + joined(entry.incident_records, record) + "|" +
           joined(entry.space_ids, [](const std::string& id) { return id; });
}

/// The answer of the trace for a map whose records reach other patches.
std::string records_beside(const open_map& map) {
    const auto pages = resident_pages_of(map.lease().picture());
    if (const auto* refused = std::get_if<refusal>(&pages)) {
        CHECK(refused->reason == refusal_reason::geometry_not_representable);
        return "overflow";
    }
    index_rows rows;
    for (const auto& directory : (*std::get_if<std::shared_ptr<const resident_pages>>(&pages))->directories)
        add_rows(*directory, rows);
    std::string text;
    for (const auto& [key, entry] : rows)
        text.append(text.empty() ? "" : ";").append(shown_beside(entry));
    return text;
}

} // namespace

TEST_SUITE_BEGIN("map_session_seeds");

TEST_CASE("a session finds and reads what C# finds and reads") {
    const auto answers = lines_of("fixtures/map/session-answers.tsv");
    scratch_folder work;
    std::size_t row = 0;
    std::optional<asked_map> asked;
    int map_index = -1;
    int index = 0;
    for (const auto& line : lines_of("fixtures/map/session-questions.tsv")) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 11);
        if (!asked || fields[0] != asked->name) {
            asked.emplace(fields[0], work.path);
            ++map_index;
            index = 0;
        }
        const auto name = std::to_string(map_index) + "-" + std::to_string(index++);
        CAPTURE(name);
        const bool damaged = fields[10] != "-";
        if (damaged)
            damage(asked->folder, fields[10]);
        const scope_text scope{std::span(fields).subspan(1, 8)};
        const auto map = asked->open();
        for (const auto& text : answer(*map, scope, fields[9])) {
            REQUIRE(row < answers.size());
            CHECK(std::string(name).append("\t").append(text) == answers[row++]);
        }
        if (damaged)
            restore(asked->folder, asked->files);
    }
    CHECK(row == answers.size());
}

TEST_CASE("the index of a one-file map says what C# wrote into the pages of the same map") {
    scratch_folder work;
    for (const std::string name : {"dense", "cave", "river", "rooms", "shore", "stacked"}) {
        CAPTURE(name);
        const auto tiled = name == "dense"
                               ? asked_map(name, work.path).open()
                               : opened(open_map::from_folder(text_of(fs::path("fixtures/map/maps") / name / "tiled")));
        const std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
        space_scope scope;
        scope.minimum = {-5000, -5000};
        scope.maximum = {5000, 5000};
        scope.limits.page_reads = 1000;
        scope.roles = roles;
        auto session = surface_session::open(tiled->lease(), scope);
        REQUIRE(std::holds_alternative<std::unique_ptr<surface_session>>(session));
        const auto found = (*std::get_if<std::unique_ptr<surface_session>>(&session))->find();
        REQUIRE(std::get_if<found_patches>(&found) != nullptr);
        REQUIRE(std::get_if<found_patches>(&found)->status == find_status::complete);

        index_rows written;
        const auto lease = tiled->lease();
        for (std::size_t i = 0; i < lease.picture().pages.directory().size(); ++i) {
            const auto page =
                lease.directory(i)->get([]() -> std::variant<directory_cell::content, bool> { return false; });
            REQUIRE(std::holds_alternative<directory_cell::content>(page));
            add_rows(**std::get_if<directory_cell::content>(&page), written);
        }
        index_rows made;
        const auto document = asked_map(name + "-file", work.path).open();
        for (const auto& directory : resident_of(*document)->directories)
            add_rows(*directory, made);

        REQUIRE(made.size() == written.size());
        for (const auto& [key, entry] : made) {
            CAPTURE(shown(key.view()));
            const auto& wanted = written.at(key);
            CHECK(entry.cells == wanted.cells);
            CHECK(entry.min_height_units == wanted.min_height_units);
            CHECK(entry.max_height_units == wanted.max_height_units);
            CHECK(entry.semantic_sha256 == wanted.semantic_sha256);
            CHECK(entry.dependencies == wanted.dependencies);
            CHECK(entry.record_ids == wanted.record_ids);
            CHECK(shown_beside(entry) == shown_beside(wanted));
        }
    }
}

TEST_CASE("a scope has C#'s digest or its first refusal") {
    for (const auto& line : lines_of("fixtures/map/session-scopes.tsv")) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 9);
        const scope_text scope{std::span(fields).first(8)};
        if (const auto refused = check_scope(scope.value)) {
            CHECK(refused_scope(*refused) == fields[8]);
            continue;
        }
        const auto digest = scope_digest(scope.value);
        REQUIRE(std::holds_alternative<std::string>(digest));
        CHECK(*std::get_if<std::string>(&digest) == fields[8]);
    }
}

TEST_SUITE_END();

TEST_SUITE_BEGIN("map_incidence_seeds");

TEST_CASE("a record is known on every other patch that its shape touches") {
    for (const auto& line : lines_of("fixtures/map/session-incidence.tsv")) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 2);
        CHECK(records_beside(*opened(open_map::from_memory(fields[0]))) == fields[1]);
    }
}

TEST_SUITE_END();

namespace {

constexpr std::array<std::string_view, 3> acquired_assets{
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "0000000000000000000000000000000000000000000000000000000000000000",
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
};

std::string acquired_grid(const map_effective_view& view) {
    membership_cold_view membership(view);
    std::string text;
    for (const float z : {0.F, 4.F, 8.F}) {
        for (const float x : {0.F, 4.F, 8.F}) {
            const auto part = query_cold_membership(membership, {{}, x, 1.5F, z});
            if (!text.empty())
                text += ' ';
            text.append(std::to_string(static_cast<int>(part.observation.status)))
                .append("/")
                .append(part.observation.space.value_or(""));
        }
    }
    return text;
}

std::string acquired_answer(const scoped_acquisition& result, bool grid) {
    const auto& view = result.view();
    const auto surface = [](const effective_surface& row) { return std::string(row.ground.id); };
    const auto read = [](const space_patch_read& row) {
        return shown(row.key) + "=" + std::to_string(static_cast<int>(row.status)) + "/" + std::string(row.digest);
    };
    const auto record = [](const space_record_read& row) {
        return std::string(row.reference.id) + "@" + shown(row.reference.anchor);
    };
    const auto range = [](const space_empty_range& row) {
        const auto& [x0, z0, x1, z1] = row.slots;
        return std::string(row.surface_id) + ":" + std::to_string(x0) + "," + std::to_string(z0) + "," +
               std::to_string(x1) + "," + std::to_string(z1);
    };
    const auto unavailable = [](const space_unavailable& row) {
        return std::string(row.what) + "@" + shown(row.key) + "=" + std::to_string(static_cast<int>(row.status));
    };
    const auto& limit = result.capacity();
    return std::to_string(static_cast<int>(view.status)) + "|" + std::to_string(result.pages_read()) + "|" +
           std::to_string(result.record_reads()) + "|" +
           (limit && limit->has(refusal_field::budget) ? shown(*limit, ',') : "-") + "|" +
           std::string(view.witness.snapshot_id) + "|" + std::string(view.scope_digest) + "|" +
           std::string(view.witness.scoped_digest) + "|" + joined(view.surfaces, surface) + "|" +
           joined(view.reads, read) + "|" + joined(view.records, record) + "|" + joined(view.known_empty, range) + "|" +
           joined(view.unavailable, unavailable) + "|" + (grid ? acquired_grid(view) : "-");
}

scoped_acquisition_result acquire_answer(const asked_map& asked, const space_scope& scope) {
    const auto map = asked.open();
    auto session = surface_session::open(map->lease(), scope);
    if (auto* failure = std::get_if<refusal>(&session))
        return std::move(*failure);
    return scoped_acquisition::acquire(**std::get_if<std::unique_ptr<surface_session>>(&session),
                                       {scope, acquired_assets});
}

void compare_acquisitions(const char* fixture) {
    scratch_folder work;
    std::optional<asked_map> asked;
    const auto lines = lines_of(fixture);
    REQUIRE_FALSE(lines.empty());
    for (const auto& line : lines) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 13);
        CAPTURE(fields[0]);
        if (!asked || fields[1] != asked->name)
            asked.emplace(fields[1], work.path);
        if (fields[10] != "-")
            damage(asked->folder, fields[10]);
        const scope_text scope{std::span(fields).subspan(2, 8)};
        const auto answer = acquire_answer(*asked, scope.value);
        const auto* error = std::get_if<refusal>(&answer);
        const auto text = error ? map_root_trace::refusal_row(*error)
                                : acquired_answer(**std::get_if<std::shared_ptr<const scoped_acquisition>>(&answer),
                                                  fields[11] == "1");
        CHECK(text == fields[12]);
        if (fields[10] != "-")
            restore(asked->folder, asked->files);
    }
}

} // namespace

TEST_CASE("scoped window facts and membership match the managed acquisition" * doctest::test_suite("map_acquisition")) {
    compare_acquisitions("fixtures/map/acquisition-directed.tsv");
}

TEST_CASE("seeded windows preserve managed refusal order and immutable facts" *
          doctest::test_suite("map_acquisition_seeds")) {
    compare_acquisitions("fixtures/map/acquisition-seeds.tsv");
}
