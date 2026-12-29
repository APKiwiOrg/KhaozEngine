#include "save_plan.hpp"

#include "file_limits.hpp"
#include "file_text.hpp"
#include "manifest_rows.hpp"
#include "manifest_write.hpp"
#include "region_read.hpp"
#include "region_source.hpp"
#include "region_write.hpp"
#include "save_read_back.hpp"
#include "worlddata/files/folder_write_os.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstring>
#include <set>

namespace khaoz::worlddata::tiles {
namespace {

using files::entry_name;
using files::folder_part;
using files::io_reason;
using region_key = std::pair<std::int32_t, std::int32_t>;

constexpr std::u16string_view manifest_spelling = u"world.json";
constexpr std::u16string_view regions_spelling = u"regions";

region_key ordered_key(region_coord key) noexcept { return {key.rz, key.rx}; }

entry_name ascii_entry(std::string_view name) { return engine_file_name(std::u16string(name.begin(), name.end())); }

std::string region_spelling(region_coord key) {
    return "r_" + std::to_string(key.rx) + '_' + std::to_string(key.rz) + ".json";
}

std::string valid_hash(const nullable_manifest_text& text) {
    if (!text)
        return {};
    auto value = spelled_text(*text);
    if (value.size() != 64 || value.find_first_not_of("0123456789abcdefABCDEF") != value.npos)
        return {};
    for (char& digit : value)
        if (digit >= 'A' && digit <= 'F')
            digit = static_cast<char>(digit + ('a' - 'A'));
    return value;
}

std::string region_hash_of(const manifest* world, region_coord key) {
    const auto* row = world ? world->find_region(key.rx, key.rz) : nullptr;
    return row ? valid_hash(row->hash) : std::string{};
}

std::string revision_text(const khaoz_tiles_file_revision& value) {
    digest256 digest;
    std::memcpy(digest.data(), value.digest.bytes, digest.size());
    return digest_hex(digest);
}

struct region_receipt {
    digest256 selected;
    std::optional<digest256> canonical;
};

void append_word(std::string& bytes, std::uint32_t value) {
    static_assert(std::endian::native == std::endian::little);
    bytes.append(std::bit_cast<std::array<char, sizeof(value)>>(value).data(), sizeof(value));
}

void append_digest(std::string& bytes, const digest256& digest) { bytes.append(file_byte_text(digest)); }

std::string encode_receipt(const std::map<region_key, region_receipt>& rows) {
    if (rows.size() > (UINT32_MAX - 4U) / 76U)
        throw std::length_error("Save receipt exceeds the file data interface");
    std::string bytes;
    bytes.reserve(4 + rows.size() * 76);
    append_word(bytes, static_cast<std::uint32_t>(rows.size()));
    for (const auto& [key, row] : rows) {
        append_word(bytes, static_cast<std::uint32_t>(key.second));
        append_word(bytes, static_cast<std::uint32_t>(key.first));
        append_digest(bytes, row.selected);
        append_word(bytes, row.canonical ? 1U : 0U);
        append_digest(bytes, row.canonical.value_or(digest256{}));
    }
    return bytes;
}

struct save_plan_error final : std::exception {
    explicit save_plan_error(khaoz_status failure) noexcept : status(failure) {}

    khaoz_status status;
};

void require_ok(khaoz_status status) {
    if (status != KHAOZ_OK)
        throw save_plan_error{status};
}

class planner {
  public:
    planner(const fp::FpScope& scope, const save_plan_request& request, save_file_ops& fs, refusal_detail& refusal)
        : scope_(scope), request_(request), fs_(fs), refusal_(refusal), suffix_(files::scratch_suffix()),
          result_{.directory = std::u16string(request.directory),
                  .guarantee = request.guarantee,
                  .previous = {},
                  .next = {},
                  .manifest_name = engine_file_name(manifest_spelling),
                  .manifest_scratch = ascii_entry("world.json" + suffix_),
                  .regions_exist = false,
                  .writes = {},
                  .recovery = {},
                  .deletes = {},
                  .receipt = {}} {}

    prepared_commit run();

  private:
    bool flag(khaoz_tiles_save_flags value) const noexcept { return (request_.input.flags & value) != 0; }
    std::string source(folder_part part, const entry_name& file) const;
    [[noreturn]] void fail(const files::error& error, folder_part part, const entry_name& file,
                           khaoz_tiles_refusal_reason reason, std::optional<region_coord> key = {});
    [[noreturn]] void refuse(khaoz_tiles_refusal_reason reason, std::optional<region_coord> key = {});
    void load_destination();
    void inspect_paths();
    void check_revision(bool partially_loaded);
    bool owns_departure(const manifest* selected, region_coord key, const entry_name& normal);
    void plan_region(region_coord key, bool resident, std::int32_t planes, bool changed, save_rows& rows);
    void plan_remaining_recovery();
    void plan_manifest(save_rows& rows);
    void record(region_coord key, const digest256& selected, std::optional<digest256> canonical);
    void discard_redundant_stage(region_coord key);
    std::optional<files::file_bytes> target_region(region_coord key, const entry_name& normal,
                                                   std::string_view expected);
    void validate_retained(region_coord key, std::int32_t planes, const files::file_bytes& bytes,
                           const entry_name& normal);

    const fp::FpScope& scope_;
    const save_plan_request& request_;
    save_file_ops& fs_;
    refusal_detail& refusal_;
    const std::string suffix_;
    prepared_commit result_;
    std::map<region_key, entry_name> stages_;
    std::map<region_key, entry_name> redundant_stages_;
    std::map<region_key, region_receipt> receipt_;
};

std::string planner::source(folder_part part, const entry_name& file) const {
    if (part == folder_part::regions)
        return file_source(request_.directory, std::array{engine_file_name(regions_spelling), file});
    return file_source(request_.directory, std::span(&file, 1));
}

void planner::fail(const files::error& error, folder_part part, const entry_name& file,
                   khaoz_tiles_refusal_reason reason, std::optional<region_coord> key) {
    const auto status = refuse_file_read(refusal_, error, reason, source(part, file), false);
    if (key && status == KHAOZ_ERROR_INVALID_ARGUMENT)
        name_region(refusal_, *key);
    throw save_plan_error{status};
}

void planner::refuse(khaoz_tiles_refusal_reason reason, std::optional<region_coord> key) {
    refusal_.reason = reason;
    if (key) {
        name_region(refusal_, *key);
        refusal_.source_name = source(folder_part::regions, ascii_entry(region_spelling(*key)));
    } else {
        refusal_.source_name = source(folder_part::root, result_.manifest_name);
    }
    throw save_plan_error{KHAOZ_ERROR_INVALID_ARGUMENT};
}

void copy_revision(world_capture& capture, std::vector<std::byte> bytes, std::string source,
                   khaoz_tiles_folder_id identity) {
    const auto digest = sha256(bytes);
    capture = {std::move(bytes), std::move(source), identity, {}};
    capture.revision.state = KHAOZ_TILES_REVISION_PRESENT;
    std::memcpy(capture.revision.digest.bytes, digest.data(), digest.size());
}

khaoz_status read_manifest(const fp::FpScope& scope, const world_capture& capture, manifest& decoded,
                           refusal_detail& refusal) {
    const auto text = decode_file_text(file_byte_text(capture.bytes));
    const manifest_input input{manifest_input_tag::original, text_view(text), capture.source, true};
    if (capture.bytes.size() > file_limits::mib) {
        const auto status = check_json_budget(input, refusal);
        if (status != KHAOZ_OK)
            return status;
    }
    return parse_manifest(scope, input, decoded, refusal);
}

void planner::load_destination() {
    auto read = fs_.read(folder_part::root, result_.manifest_name, {file_limits::manifest_bytes});
    if (const auto* error = std::get_if<files::error>(&read)) {
        if (error->reason == io_reason::file_missing)
            return;
        fail(*error, folder_part::root, result_.manifest_name, KHAOZ_TILES_REASON_MANIFEST_READ_FAILED);
    }
    auto capture = std::make_shared<world_capture>();
    copy_revision(*capture, std::move(std::get<files::file_bytes>(read).bytes),
                  source(folder_part::root, result_.manifest_name), request_.identity);
    result_.previous.revision = capture->revision;
    manifest decoded;
    const auto status = read_manifest(scope_, *capture, decoded, refusal_);
    if (status == KHAOZ_OK) {
        result_.previous.content = std::move(decoded);
        result_.previous.capture = std::move(capture);
    } else if (status != KHAOZ_ERROR_INVALID_ARGUMENT ||
               refusal_.reason == KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED) {
        require_ok(status);
    }
    refusal_ = {};
}

void planner::check_revision(bool partially_loaded) {
    const auto& baseline = request_.input.baseline;
    const auto& actual = result_.previous.revision;
    const bool create_conflict = flag(KHAOZ_TILES_SAVE_CREATE) && actual.state != KHAOZ_TILES_REVISION_ABSENT;
    const bool tracked_conflict =
        flag(KHAOZ_TILES_SAVE_BASELINE_KNOWN) && !same_save_revision(baseline, actual) &&
        !(flag(KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN) && same_save_revision(request_.input.uncertain, actual));
    if (create_conflict || (tracked_conflict && !flag(KHAOZ_TILES_SAVE_REPLACE))) {
        if (baseline.state == KHAOZ_TILES_REVISION_PRESENT)
            refusal_.expected_hash = revision_text(baseline);
        if (actual.state == KHAOZ_TILES_REVISION_PRESENT)
            refusal_.actual_hash = revision_text(actual);
        const auto* before = request_.baseline;
        const auto& after = result_.previous.content;
        refusal_.disk_region_comparable = before && after.has_value();
        if (before && after) {
            refusal_.disk_other_manifest = encode_manifest_metadata(*before) != encode_manifest_metadata(*after);
            for (const auto& [key, index] : before->known) {
                const auto* new_row = after->find_region(key.first, key.second);
                const auto& old_row = required_row(required_row(before->regions).at(index));
                if (!new_row)
                    refusal_.disk_removed_regions.push_back({key.first, key.second});
                else if (valid_hash(old_row.hash) != valid_hash(new_row->hash))
                    refusal_.disk_changed_regions.push_back({key.first, key.second});
            }
            for (const auto& [key, index] : after->known)
                if (!before->known.contains(key))
                    refusal_.disk_added_regions.push_back({key.first, key.second});
        }
        refuse(KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK);
    }
    if (flag(KHAOZ_TILES_SAVE_REPLACE) && partially_loaded)
        refuse(KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS);
}

void planner::record(region_coord key, const digest256& selected, std::optional<digest256> canonical) {
    receipt_.emplace(ordered_key(key), region_receipt{selected, canonical});
}

void planner::discard_redundant_stage(region_coord key) {
    auto staged = redundant_stages_.extract(ordered_key(key));
    if (!staged.empty())
        result_.deletes.push_back({key, std::move(staged.mapped())});
}

bool planner::owns_departure(const manifest* selected, region_coord key, const entry_name& normal) {
    if (selected && selected->find_region(key.rx, key.rz))
        return true;
    const bool attempt_won = flag(KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN) &&
                             same_save_revision(result_.previous.revision, request_.input.uncertain);
    if (!attempt_won || !selected)
        return false;
    const auto expected = region_hash_of(request_.baseline, key);
    if (expected.empty())
        return false;
    const auto read = fs_.read(folder_part::regions, normal, {file_limits::region_bytes});
    const auto* bytes = std::get_if<files::file_bytes>(&read);
    return bytes && digest_hex(sha256(bytes->bytes)) == expected;
}

void planner::inspect_paths() {
    const auto region_directory = engine_file_name(regions_spelling);
    std::optional<entry_name> unsafe;
    const auto root = fs_.visit(folder_part::root, [&](std::u16string_view name, files::entry_kind kind) {
        if ((save_entry_matches(name, regions_spelling) && kind != files::entry_kind::folder) ||
            (save_entry_matches(name, manifest_spelling) && kind == files::entry_kind::link))
            unsafe = engine_file_name(name);
        return !unsafe;
    });
    if (const auto* error = std::get_if<files::error>(&root))
        require_ok(refuse_file_read(refusal_, *error, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED,
                                    file_source(request_.directory, {}), false));
    constexpr files::error unsafe_path{io_reason::unsafe_path, files::operation::list, 0, {}, {}};
    if (unsafe)
        fail(unsafe_path, folder_part::root, *unsafe, KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE);

    std::optional<region_coord> unsafe_key;
    const auto list = fs_.visit(folder_part::regions, [&](std::u16string_view name, files::entry_kind kind) {
        const auto region = save_region_entry(name);
        if (!region)
            return true;
        if (kind == files::entry_kind::link) {
            unsafe = engine_file_name(name);
            unsafe_key = region->key;
            return false;
        }
        if (kind != files::entry_kind::file || !region->exact)
            return true;
        const auto key = region->key;
        const auto* previous = result_.previous.content ? &*result_.previous.content : nullptr;
        if (region->staged_hash.empty()) {
            if (state_of(request_.snapshot, key) == KHAOZ_TILES_ABSENT) {
                auto normal = engine_file_name(name);
                if (owns_departure(previous, key, normal))
                    result_.deletes.push_back({key, std::move(normal)});
            }
        } else if (previous) {
            const auto* row = previous->find_region(key.rx, key.rz);
            if (row && std::ranges::equal(valid_hash(row->hash), region->staged_hash))
                stages_.try_emplace(ordered_key(region->key), engine_file_name(name));
        }
        return true;
    });
    if (const auto* error = std::get_if<files::error>(&list)) {
        if (error->reason == io_reason::directory_missing)
            return;
        fail(*error, folder_part::root, region_directory, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED);
    }
    if (unsafe)
        fail(unsafe_path, folder_part::regions, *unsafe, KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE, unsafe_key);
    result_.regions_exist = true;
}

std::optional<files::file_bytes> planner::target_region(region_coord key, const entry_name& normal,
                                                        std::string_view expected) {
    if (expected.empty())
        return {};
    auto read = fs_.read(folder_part::regions, normal, {file_limits::region_bytes});
    if (const auto* error = std::get_if<files::error>(&read)) {
        if (error->reason == io_reason::out_of_memory || error->reason == io_reason::unsafe_path)
            fail(*error, folder_part::regions, normal, KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE, key);
    } else if (digest_hex(sha256(std::get<files::file_bytes>(read).bytes)) == expected) {
        auto redundant = stages_.extract(ordered_key(key));
        if (!redundant.empty())
            redundant_stages_.insert(std::move(redundant));
        return std::get<files::file_bytes>(std::move(read));
    }
    auto candidate = stages_.extract(ordered_key(key));
    if (candidate.empty())
        return {};
    const auto& staged = candidate.mapped();
    auto stage = fs_.read(folder_part::regions, staged, {file_limits::region_bytes});
    if (const auto* error = std::get_if<files::error>(&stage)) {
        switch (error->reason) {
        case io_reason::file_missing:
        case io_reason::directory_missing:
        case io_reason::limit_exceeded:
        case io_reason::not_regular:
            return {};
        default:
            fail(*error, folder_part::regions, staged, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED, key);
        }
    }
    auto& bytes = std::get<files::file_bytes>(stage);
    if (digest_hex(sha256(bytes.bytes)) != expected)
        return {};
    result_.recovery.push_back({key, std::move(candidate.mapped()), normal});
    return std::move(bytes);
}

khaoz_status decode_payload(const fp::FpScope& scope, std::string_view bytes, region_coord key, std::int32_t planes,
                            std::string_view source, region_block& decoded, refusal_detail& refusal) {
    const auto with_region = [&](khaoz_status status) {
        if (status != KHAOZ_OK)
            name_region(refusal, key);
        return status;
    };
    if (bytes.size() > file_limits::region_bytes)
        return with_region(refuse_file_limit(refusal, source, {"bytes", bytes.size(), file_limits::region_bytes}));
    const auto text = decode_file_text(bytes);
    if (bytes.size() > file_limits::mib) {
        const auto status = check_json_budget({manifest_input_tag::original, text_view(text), source, true}, refusal);
        if (status != KHAOZ_OK)
            return with_region(status);
    }
    return with_region(decode_region_body(scope, {text_view(text), source, key, true}, planes, decoded, refusal));
}

void planner::validate_retained(region_coord key, std::int32_t planes, const files::file_bytes& bytes,
                                const entry_name& normal) {
    region_block decoded;
    const auto path = source(folder_part::regions, normal);
    require_ok(decode_payload(scope_, file_byte_text(bytes.bytes), key, planes, path, decoded, refusal_));
}

void planner::plan_region(region_coord key, bool resident, std::int32_t planes, bool changed, save_rows& rows) {
    const auto& snapshot = request_.snapshot;
    const auto* previous = result_.previous.content ? result_.previous.content->find_region(key.rx, key.rz) : nullptr;
    const auto previous_hash = previous ? valid_hash(previous->hash) : std::string{};
    const auto spelling = region_spelling(key);
    const auto normal = ascii_entry(spelling);
    const auto* carried = tile_part<source_hash>(snapshot, source_kind, key);

    if (!resident) {
        const auto expected = carried ? valid_hash(carried->text) : std::string{};
        if (expected.empty() || expected != previous_hash) {
            if (!expected.empty())
                refusal_.expected_hash = expected;
            if (!previous_hash.empty())
                refusal_.actual_hash = previous_hash;
            refuse(KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS, key);
        }
        const auto retained = target_region(key, normal, expected);
        if (!retained) {
            refusal_.expected_hash = expected;
            refuse(KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE, key);
        }
        validate_retained(key, planes, *retained, normal);
        rows.hashes.push_back({key.rx, key.rz, carried->text});
        record(key, sha256(retained->bytes), {});
        discard_redundant_stage(key);
        return;
    }

    auto bytes = write_region_file(snapshot, key, refusal_);
    const auto canonical = sha256(std::as_bytes(std::span(bytes)));
    const auto canonical_hash = digest_hex(canonical);
    const bool matches_baseline =
        flag(KHAOZ_TILES_SAVE_BASELINE_KNOWN) && same_save_revision(result_.previous.revision, request_.input.baseline);
    const bool matches_uncertain = flag(KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN) &&
                                   same_save_revision(result_.previous.revision, request_.input.uncertain);
    const bool candidates_agree = !flag(KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN) ||
                                  (!previous_hash.empty() && previous_hash == region_hash_of(request_.baseline, key) &&
                                   previous_hash == region_hash_of(request_.uncertain, key));
    const bool canonical_match = previous_hash == canonical_hash;
    const bool retain_home =
        !changed && flag(KHAOZ_TILES_SAVE_HOME) && candidates_agree && (matches_baseline || matches_uncertain);
    const bool retain = !flag(KHAOZ_TILES_SAVE_FORCE) && previous && (canonical_match || retain_home);
    const bool admitted_home = retain_home && previous && required_row(result_.previous.content).plane_count == planes;
    std::optional<digest256> retained_digest;
    if (retain || stages_.contains(ordered_key(key))) {
        const auto retained = target_region(key, normal, previous_hash);
        if (retain && retained && (canonical_match || admitted_home))
            retained_digest = sha256(retained->bytes);
    }

    if (!retained_digest || !admitted_home) {
        region_block decoded;
        const auto path = source(folder_part::regions, normal);
        require_ok(decode_payload(scope_, bytes, key, planes, path, decoded, refusal_));
        require_ok(check_saved_region(*find_region(snapshot, key), decoded, path, refusal_));
    }
    if (retained_digest) {
        rows.hashes.push_back(*previous);
        record(key, *retained_digest, canonical);
        discard_redundant_stage(key);
        return;
    }
    rows.hashes.push_back({key.rx, key.rz, canonical_hash});
    record(key, canonical, canonical);
    result_.writes.push_back({key, normal, ascii_entry(spelling + '.' + canonical_hash + ".new"),
                              ascii_entry(spelling + suffix_), std::move(bytes), previous_hash == canonical_hash});
}

void planner::plan_remaining_recovery() {
    if (!result_.previous.content)
        return;
    for (const auto& row : required_row(result_.previous.content->regions)) {
        const auto& previous = required_row(row);
        const region_coord key{previous.rx, previous.rz};
        const auto ordered = ordered_key(key);
        const auto normal = ascii_entry(region_spelling(key));
        if (stages_.contains(ordered))
            static_cast<void>(target_region(key, normal, valid_hash(previous.hash)));
    }
}

void planner::plan_manifest(save_rows& rows) {
    const auto& snapshot = request_.snapshot;
    const auto* header = tile_part<manifest>(snapshot, manifest_kind);
    if (header && header->markers)
        rows.markers = *header->markers;
    const auto text = write_manifest_file(snapshot, rows, refusal_);
    const auto source_name = source(folder_part::root, result_.manifest_name);
    if (text.size() > file_limits::manifest_bytes)
        require_ok(refuse_file_limit(refusal_, source_name, {"bytes", text.size(), file_limits::manifest_bytes}));
    auto capture = std::make_shared<world_capture>();
    const auto bytes = std::as_bytes(std::span(text));
    copy_revision(*capture, {bytes.begin(), bytes.end()}, source_name, request_.identity);
    manifest decoded;
    require_ok(read_manifest(scope_, *capture, decoded, refusal_));
    require_ok(check_saved_manifest(snapshot, rows, decoded, source_name, refusal_));
    result_.next = {capture->revision, std::move(capture), std::move(decoded)};
}

prepared_commit planner::run() {
    const auto& snapshot = request_.snapshot;
    require_covered(snapshot, KHAOZ_TILES_RESIDENTS, refusal_);
    require_covered(snapshot, KHAOZ_TILES_MANIFEST, refusal_);
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    if (!geometry)
        throw save_plan_error{KHAOZ_ERROR_INTERNAL};
    const auto planes = geometry->plane_count;
    if (planes < 1) {
        refusal_.plane_count = planes;
        refuse(KHAOZ_TILES_REASON_MANIFEST_PLANE_COUNT_INVALID);
    }
    if (std::cmp_greater(planes, file_limits::planes))
        require_ok(refuse_file_limit(refusal_, source(folder_part::root, result_.manifest_name),
                                     {"planeCount", static_cast<std::uint64_t>(planes), file_limits::planes}));

    load_destination();
    const auto nonresident = known_regions(snapshot);
    check_revision(nonresident.begin() != nonresident.end());
    inspect_paths();
    std::set<region_key> changed;
    for (const auto key : std::span(request_.input.changed, request_.input.changed_count))
        changed.insert(ordered_key({key.rx, key.rz}));

    save_rows rows;
    for (const auto entry : regions_of(snapshot)) {
        if (entry.membership != KHAOZ_TILES_ABSENT)
            plan_region(entry.coord(), entry.membership == KHAOZ_TILES_RESIDENT, planes,
                        changed.contains(ordered_key(entry.coord())), rows);
    }
    plan_remaining_recovery();
    plan_manifest(rows);
    result_.receipt = encode_receipt(receipt_);
    return std::move(result_);
}

} // namespace

bool same_save_revision(const khaoz_tiles_file_revision& a, const khaoz_tiles_file_revision& b) noexcept {
    return a.state == b.state && (a.state != KHAOZ_TILES_REVISION_PRESENT ||
                                  std::memcmp(a.digest.bytes, b.digest.bytes, sizeof(a.digest.bytes)) == 0);
}

khaoz_status prepare_version_save(const fp::FpScope& scope, const save_plan_request& request, save_file_ops& fs,
                                  std::optional<prepared_commit>& result, refusal_detail& refusal) {
    try {
        result.emplace(planner(scope, request, fs, refusal).run());
        return KHAOZ_OK;
    } catch (const save_plan_error& error) {
        return error.status;
    } catch (const write_refused&) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
}

} // namespace khaoz::worlddata::tiles
