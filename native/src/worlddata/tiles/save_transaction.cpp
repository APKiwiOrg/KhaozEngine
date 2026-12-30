#include "save_transaction.hpp"

#include "abi/tiles_outputs.hpp"
#include "byte_codec.hpp"
#include "common/fp_scope.hpp"
#include "file_limits.hpp"
#include "file_text.hpp"
#include "manifest.hpp"
#include "read_types.hpp"
#include "world_file.hpp"

#include <array>
#include <charconv>
#include <unordered_map>

namespace khaoz::worlddata::tiles {
namespace {

template <class Operation>
auto file_operation(Operation operation, files::operation step) noexcept -> decltype(operation()) {
    try {
        return operation();
    } catch (const std::bad_alloc&) {
        return files::error{files::io_reason::out_of_memory, step, 0, {}, {}};
    } catch (...) {
        return files::error{files::io_reason::io, step, 0, {}, {}};
    }
}

} // namespace

save_step_result locked_save_file_ops::execute(const save_step& step, std::span<const std::byte> bytes) noexcept {
    constexpr files::error invalid_handle{files::io_reason::invalid_state, files::operation::write, 0, {}, {}};
    if (step.kind == save_file_step::promote_region || step.kind == save_file_step::replace_stage ||
        step.kind == save_file_step::replace_manifest) {
        using rename = files::result<files::rename_result>;
        const auto result = file_operation(
            [&]() -> rename {
                if (step.kind == save_file_step::promote_region)
                    return folder_.promote_region(*step.source, *step.destination);
                if (!sealed_)
                    return files::rename_result{files::rename_effect::unchanged, invalid_handle};
                auto moved = folder_.replace(*sealed_, *step.destination);
                sealed_.reset();
                return moved;
            },
            files::operation::rename);
        if (const auto* effect = std::get_if<files::rename_result>(&result))
            return {effect->effect, effect->failure};
        return {files::rename_effect::unknown, *std::get_if<files::error>(&result)};
    }
    const auto result = file_operation(
        [&]() -> files::outcome {
            switch (step.kind) {
            case save_file_step::create_directory:
                return folder_.ensure_regions();
            case save_file_step::create_file: {
                auto file = folder_.create_fresh(step.folder, *step.source);
                if (const auto* error = std::get_if<files::error>(&file))
                    return *error;
                fresh_.emplace(std::get<files::fresh_file>(std::move(file)));
                return {};
            }
            case save_file_step::write:
                return fresh_ ? fresh_->write(bytes) : files::outcome{invalid_handle};
            case save_file_step::flush_file:
                return fresh_ ? fresh_->flush(step.guarantee)
                              : folder_.flush_existing(step.folder, *step.source, step.guarantee);
            case save_file_step::seal_file: {
                if (!fresh_)
                    return invalid_handle;
                auto sealed = std::move(*fresh_).seal();
                fresh_.reset();
                if (const auto* error = std::get_if<files::error>(&sealed))
                    return *error;
                sealed_.emplace(std::get<files::sealed_file>(std::move(sealed)));
                return {};
            }
            case save_file_step::abandon_file:
                fresh_.reset();
                sealed_.reset();
                return {};
            case save_file_step::flush_directory:
                return folder_.flush_directory(step.folder, step.guarantee);
            case save_file_step::remove:
                return folder_.remove_regular(step.folder, *step.source);
            default:
                return files::error{files::io_reason::invalid_state, files::operation::write, 0, {}, {}};
            }
        },
        files::operation::write);
    const auto* failure = std::get_if<files::error>(&result);
    return {files::rename_effect::unchanged, failure ? std::optional{*failure} : std::nullopt};
}

files::result<files::file_bytes> locked_save_file_ops::read(files::folder_part part, const files::entry_name& name,
                                                            files::read_limit limit) noexcept {
    return file_operation([&] { return folder_.read(part, name, limit); }, files::operation::read);
}

files::outcome
locked_save_file_ops::visit(files::folder_part part,
                            const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept {
    return file_operation([&] { return folder_.visit(part, entry); }, files::operation::list);
}

namespace {

using files::entry_kind;
using files::entry_name;
using files::folder_part;
using files::io_reason;

constexpr std::size_t digest_digits = 2 * sizeof(digest256);
constexpr std::u16string_view manifest_name = u"world.json";
constexpr std::u16string_view regions_name = u"regions";

char lower_ascii(char16_t unit) noexcept {
    if (unit >= u'A' && unit <= u'Z')
        unit = static_cast<char16_t>(unit + (u'a' - u'A'));
    return unit < 128 ? static_cast<char>(unit) : '\0';
}

template <class Char> std::string hash_text(std::basic_string_view<Char> value) {
    if (value.size() != digest_digits)
        return {};
    std::string hash;
    hash.reserve(digest_digits);
    for (const auto unit : value) {
        const char ch = lower_ascii(static_cast<char16_t>(unit));
        if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
            return {};
        hash.push_back(ch);
    }
    return hash;
}

std::string expected_hash(const manifest_region& row) {
    const text_ref text(row.hash);
    if (const auto* bytes = text.bytes())
        return hash_text(*bytes);
    if (const auto* units = text.units())
        return hash_text(*units);
    return {};
}

entry_name name_of(std::u16string_view name) {
    auto parsed = entry_name::parse(name);
    if (const auto* failure = std::get_if<files::error>(&parsed)) {
        if (failure->reason == io_reason::out_of_memory)
            throw std::bad_alloc{};
        throw std::invalid_argument("Invalid recovery entry name");
    }
    return std::get<entry_name>(std::move(parsed));
}

entry_name ascii_name(std::string_view name) { return name_of(std::u16string(name.begin(), name.end())); }

std::string normal_name(region_coord key) {
    return "r_" + std::to_string(key.rx) + "_" + std::to_string(key.rz) + ".json";
}

bool coordinate(std::string_view text, std::int32_t& value) noexcept {
    if (text.empty() || text == "-0" || (text.front() == '0' && text.size() != 1) || text.starts_with("-0"))
        return false;
    const auto* begin = text.data();
    const auto* end = begin + text.size();
    const auto parsed = std::from_chars(begin, end, value);
    return parsed.ec == std::errc{} && parsed.ptr == end;
}

std::optional<save_region_name> owned_region(std::u16string_view name) {
    constexpr std::size_t maximum = 2 + 11 + 1 + 11 + 5 + 1 + digest_digits + 4;
    if (name.size() > maximum)
        return {};
    std::array<char, maximum> lower{};
    bool exact = true;
    for (std::size_t index = 0; index < name.size(); ++index) {
        lower[index] = lower_ascii(name[index]);
        exact = exact && static_cast<char16_t>(lower[index]) == name[index];
    }
    std::string_view text(lower.data(), name.size());
    if (!text.starts_with("r_"))
        return {};
    const auto separator = text.find('_', 2);
    const auto extension = text.find(".json", 2);
    region_coord key{};
    if (separator == text.npos || extension == text.npos || separator >= extension ||
        !coordinate(text.substr(2, separator - 2), key.rx) ||
        !coordinate(text.substr(separator + 1, extension - separator - 1), key.rz))
        return {};
    const auto suffix = text.substr(extension + 5);
    if (suffix.empty())
        return save_region_name{key, {}, exact};
    if (suffix.size() != 1 + digest_digits + 4 || suffix.front() != '.' || !suffix.ends_with(".new"))
        return {};
    const auto hash = suffix.substr(1, digest_digits);
    if (hash.find_first_not_of("0123456789abcdef") != hash.npos)
        return {};
    return save_region_name{key, name.substr(extension + 6, digest_digits), exact};
}

bool matches_name(std::u16string_view name, std::u16string_view expected) {
    return std::ranges::equal(
        name, expected, [](char16_t lhs, char16_t rhs) { return static_cast<char16_t>(lower_ascii(lhs)) == rhs; });
}

bool scratch_name(std::u16string_view name, std::u16string_view prefix) {
    constexpr std::size_t guid_digits = 32;
    return name.size() == prefix.size() + guid_digits + 4 && name.starts_with(prefix) && name.ends_with(u".tmp") &&
           name.substr(prefix.size(), guid_digits).find_first_not_of(u"0123456789abcdef") == name.npos;
}

bool region_scratch(std::u16string_view name) {
    constexpr std::size_t suffix_size = 1 + 32 + 4;
    if (name.size() <= suffix_size || name[name.size() - suffix_size] != u'.')
        return false;
    const auto prefix = name.substr(0, name.size() - suffix_size);
    const auto region = owned_region(prefix);
    return region && region->exact && region->staged_hash.empty() &&
           scratch_name(name, name.substr(0, prefix.size() + 1));
}

bool damaged(const files::error& failure) noexcept {
    return failure.reason == io_reason::file_missing || failure.reason == io_reason::directory_missing ||
           failure.reason == io_reason::limit_exceeded || failure.reason == io_reason::not_regular;
}

class recovery {
  public:
    recovery(const prepared_recovery& plan, khaoz_tiles_finish_mode mode, save_file_ops& fs)
        : plan_(plan), fs_(fs), verify_(mode == KHAOZ_TILES_FINISH_VERIFY) {}

    khaoz_tiles_save_reply run();

  private:
    bool preflight();
    bool admit(manifest& world);
    bool settle_stages(const manifest& world);
    bool settle(const manifest_region& row, const entry_name& staged);
    bool verify_normal(const manifest_region& row);
    bool clean(const manifest& world);
    bool barrier();
    bool perform(const save_step& step, std::optional<region_coord> key = {});
    bool matches(const files::result<files::file_bytes>& read, std::string_view expected) const;
    bool fail(files::error error, folder_part parent, const entry_name& file, khaoz_tiles_refusal_reason reason,
              std::optional<region_coord> key = {});
    bool reject(refusal_detail& detail, khaoz_status status, std::optional<region_coord> key = {});
    std::string source(folder_part parent, const entry_name& name) const;

    const prepared_recovery& plan_;
    save_file_ops& fs_;
    bool verify_;
    bool staged_ = false;
    bool regions_exist_ = true;
    bool barred_ = false;
    khaoz_tiles_save_reply reply_{};
};

std::string recovery::source(folder_part parent, const entry_name& name) const {
    if (parent == folder_part::regions)
        return file_source(plan_.directory, std::array{name_of(regions_name), name});
    return file_source(plan_.directory, std::span(&name, 1));
}

bool recovery::reject(refusal_detail& detail, khaoz_status status, std::optional<region_coord> key) {
    if (key) {
        detail.rx = key->rx;
        detail.rz = key->rz;
    }
    plan_.status = input_result(status, detail, reply_.refusal);
    return false;
}

bool recovery::fail(files::error error, folder_part parent, const entry_name& file, khaoz_tiles_refusal_reason reason,
                    std::optional<region_coord> key) {
    refusal_detail detail;
    const auto status = refuse_file_read(detail, error, reason, source(parent, file), false);
    return reject(detail, status, key);
}

bool recovery::preflight() {
    const files::error unsafe{io_reason::unsafe_path, files::operation::list, 0, {}, {}};
    std::optional<entry_name> unsafe_root;
    const auto root = fs_.visit(folder_part::root, [&](std::u16string_view name, entry_kind kind) {
        if (kind == entry_kind::link && matches_name(name, manifest_name))
            unsafe_root = name_of(name);
        if (kind == entry_kind::file && (scratch_name(name, u"world.json.") || scratch_name(name, u".tilewrite-")))
            ++reply_.leftover;
        return !unsafe_root;
    });
    if (const auto* failure = std::get_if<files::error>(&root)) {
        refusal_detail detail;
        const auto status = refuse_file_read(detail, *failure, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED,
                                             file_source(plan_.directory, {}), false);
        return reject(detail, status);
    }
    if (unsafe_root)
        return fail(unsafe, folder_part::root, *unsafe_root, KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE);
    std::optional<std::pair<entry_name, region_coord>> unsafe_region;
    const auto regions = fs_.visit(folder_part::regions, [&](std::u16string_view name, entry_kind kind) {
        if (const auto owned = owned_region(name)) {
            if (kind == entry_kind::link)
                unsafe_region.emplace(name_of(name), owned->key);
            staged_ = staged_ || (owned->exact && !owned->staged_hash.empty());
        }
        if (kind == entry_kind::file && (region_scratch(name) || scratch_name(name, u".tilewrite-")))
            ++reply_.leftover;
        return !unsafe_region;
    });
    if (const auto* failure = std::get_if<files::error>(&regions)) {
        if (failure->reason != io_reason::directory_missing)
            return fail(*failure, folder_part::root, name_of(regions_name), KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED);
        regions_exist_ = false;
    }
    if (unsafe_region)
        return fail(unsafe, folder_part::regions, unsafe_region->first, KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE,
                    unsafe_region->second);
    return true;
}

bool recovery::admit(manifest& world) {
    const auto name = name_of(manifest_name);
    const auto read = fs_.read(folder_part::root, name, {file_limits::manifest_bytes});
    if (const auto* failure = std::get_if<files::error>(&read)) {
        if (!verify_ && failure->reason == io_reason::file_missing)
            return false;
        return fail(*failure, folder_part::root, name, KHAOZ_TILES_REASON_MANIFEST_READ_FAILED);
    }
    const auto& bytes = std::get<files::file_bytes>(read).bytes;
    const auto decoded = decode_file_text(file_byte_text(bytes));
    const auto path = source(folder_part::root, name);
    const manifest_input input{manifest_input_tag::original, text_view(decoded), path, true};
    refusal_detail detail;
    if (bytes.size() > file_limits::mib) {
        if (const auto status = check_json_budget(input, detail); status != KHAOZ_OK)
            return reject(detail, status);
    }
    const fp::FpScope fp;
    const auto status = parse_manifest(fp, input, world, detail);
    if (status == KHAOZ_OK)
        return true;
    if (!verify_ && status == KHAOZ_ERROR_INVALID_ARGUMENT)
        return false;
    return reject(detail, status);
}

bool recovery::matches(const files::result<files::file_bytes>& read, std::string_view expected) const {
    const auto* bytes = std::get_if<files::file_bytes>(&read);
    return bytes && digest_hex(sha256(bytes->bytes)) == expected;
}

bool recovery::perform(const save_step& step, std::optional<region_coord> key) {
    const auto result = fs_.execute(step, {});
    if (step.kind == save_file_step::promote_region && result.effect == files::rename_effect::replaced)
        ++reply_.promoted;
    if (result.failure) {
        const auto fallback = name_of(step.folder == folder_part::root ? manifest_name : regions_name);
        return fail(*result.failure, step.source ? step.folder : folder_part::root,
                    step.source ? *step.source : fallback, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED, key);
    }
    return true;
}

bool recovery::barrier() {
    if (barred_)
        return true;
    const auto name = name_of(manifest_name);
    const auto guarantee = plan_.guarantee;
    if (guarantee == files::durability::local_power_loss &&
        !perform({save_file_step::flush_file, folder_part::root, &name, nullptr, guarantee}))
        return false;
    barred_ = perform({save_file_step::flush_directory, folder_part::root, nullptr, nullptr, guarantee}) &&
              (!regions_exist_ ||
               perform({save_file_step::flush_directory, folder_part::regions, nullptr, nullptr, guarantee}));
    return barred_;
}

bool recovery::settle_stages(const manifest& world) {
    std::unordered_map<const manifest_region*, entry_name> stages;
    const auto listed = fs_.visit(folder_part::regions, [&](std::u16string_view name, entry_kind kind) {
        if (kind != entry_kind::file)
            return true;
        const auto own = owned_region(name);
        if (!own || !own->exact || own->staged_hash.empty())
            return true;
        const auto* row = world.find_region(own->key.rx, own->key.rz);
        if (row && expected_hash(*row) == hash_text(own->staged_hash))
            stages.try_emplace(row, name_of(name));
        return true;
    });
    if (const auto* failure = std::get_if<files::error>(&listed))
        return fail(*failure, folder_part::root, name_of(regions_name), KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED);
    if (stages.empty())
        return true;
    for (const auto& entry : required_row(world.regions)) {
        const auto& row = required_row(entry);
        const auto found = stages.find(&row);
        if (found != stages.end() && !settle(row, found->second))
            return false;
    }
    return true;
}

bool recovery::settle(const manifest_region& row, const entry_name& staged) {
    const auto expected = expected_hash(row);
    const region_coord key{row.rx, row.rz};
    const auto read = fs_.read(folder_part::regions, staged, {file_limits::region_bytes});
    if (const auto* error = std::get_if<files::error>(&read)) {
        return damaged(*error) ||
               fail(*error, folder_part::regions, staged, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED, key);
    }
    if (!matches(read, expected))
        return true;
    const auto file = ascii_name(normal_name(key));
    const auto current = fs_.read(folder_part::regions, file, {file_limits::region_bytes});
    if (const auto* error = std::get_if<files::error>(&current); error && !damaged(*error))
        return fail(*error, folder_part::regions, file, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED, key);
    if (matches(current, expected)) {
        if (!barrier() ||
            !perform({save_file_step::remove, folder_part::regions, &staged, nullptr, plan_.guarantee}, key))
            return false;
        ++reply_.removed;
        return true;
    }
    return barrier() &&
           perform({save_file_step::promote_region, folder_part::regions, &staged, &file, plan_.guarantee}, key);
}

bool recovery::verify_normal(const manifest_region& row) {
    const region_coord key{row.rx, row.rz};
    const auto file = ascii_name(normal_name(key));
    const auto expected = expected_hash(row);
    const auto read = fs_.read(folder_part::regions, file, {file_limits::region_bytes});
    const auto* error = std::get_if<files::error>(&read);
    if (error && !damaged(*error))
        return fail(*error, folder_part::regions, file, KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE, key);
    if (!expected.empty() && matches(read, expected))
        return true;
    refusal_detail detail;
    detail.reason = KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE;
    detail.source_name = source(folder_part::regions, file);
    if (!expected.empty())
        detail.expected_hash = expected;
    if (!error)
        detail.actual_hash = digest_hex(sha256(std::get<files::file_bytes>(read).bytes));
    return reject(detail, KHAOZ_ERROR_INVALID_ARGUMENT, key);
}

bool recovery::clean(const manifest& world) {
    constexpr std::size_t batch = 1024;
    for (;;) {
        std::vector<std::pair<entry_name, region_coord>> remove;
        const auto listed = fs_.visit(folder_part::regions, [&](std::u16string_view name, entry_kind kind) {
            if (kind != entry_kind::file)
                return true;
            const auto own = owned_region(name);
            if (!own || !own->exact || own->staged_hash.empty())
                return true;
            const auto* row = world.find_region(own->key.rx, own->key.rz);
            if (!row || expected_hash(*row) != hash_text(own->staged_hash))
                remove.emplace_back(name_of(name), own->key);
            return remove.size() < batch;
        });
        if (const auto* failure = std::get_if<files::error>(&listed))
            return fail(*failure, folder_part::root, name_of(regions_name), KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED);
        if (remove.empty())
            return true;
        if (!barrier())
            return false;
        for (const auto& [name, key] : remove) {
            if (!perform({save_file_step::remove, folder_part::regions, &name, nullptr, plan_.guarantee}, key))
                return false;
            ++reply_.removed;
        }
        if (remove.size() < batch)
            return true;
    }
}

khaoz_tiles_save_reply recovery::run() {
    if (!preflight())
        return reply_;
    if (!verify_ && !staged_) {
        reply_.outcome = KHAOZ_TILES_SAVE_SAVED;
        return reply_;
    }
    manifest world;
    if (!admit(world)) {
        if (!verify_ && plan_.status == KHAOZ_OK && !reply_.refusal.present)
            reply_.outcome = KHAOZ_TILES_SAVE_SAVED;
        return reply_;
    }
    const auto& rows = required_row(world.regions);
    if (staged_ && !settle_stages(world))
        return reply_;
    if (verify_) {
        for (const auto& row : rows)
            if (!verify_normal(required_row(row)))
                return reply_;
        if (!barrier())
            return reply_;
    }
    if (regions_exist_ && !clean(world))
        return reply_;
    const auto directory = regions_exist_ ? folder_part::regions : folder_part::root;
    if (barred_ && !perform({save_file_step::flush_directory, directory, nullptr, nullptr, plan_.guarantee}))
        return reply_;
    reply_.outcome = KHAOZ_TILES_SAVE_SAVED;
    return reply_;
}

} // namespace

std::optional<save_region_name> save_region_entry(std::u16string_view name) { return owned_region(name); }

bool save_entry_matches(std::u16string_view name, std::u16string_view expected) { return matches_name(name, expected); }

bool save_scratch_entry(folder_part part, std::u16string_view name) {
    return part == folder_part::root ? scratch_name(name, u"world.json.") : region_scratch(name);
}

khaoz_tiles_save_reply finish_recovery(const prepared_recovery& plan, khaoz_tiles_finish_mode mode,
                                       save_file_ops& files) noexcept {
    try {
        return recovery(plan, mode, files).run();
    } catch (const std::bad_alloc&) {
        plan.status = KHAOZ_ERROR_OUT_OF_MEMORY;
    } catch (...) {
        plan.status = KHAOZ_ERROR_INTERNAL;
    }
    return {};
}

} // namespace khaoz::worlddata::tiles
