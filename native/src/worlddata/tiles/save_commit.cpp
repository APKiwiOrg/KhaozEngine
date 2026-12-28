#include "save_plan.hpp"

#include "file_limits.hpp"
#include "region_write.hpp"
#include "save_failure.hpp"

#include <algorithm>

namespace khaoz::worlddata::tiles {
namespace {

using files::durability;
using files::entry_name;
using files::folder_part;
using files::io_reason;

struct step_failure {
    files::error error;
    folder_part folder;
    const entry_name* name;
    std::optional<region_coord> key;
};

constexpr files::error manifest_changed{io_reason::read_changed, files::operation::read, 0, {}, {}};

class transaction {
  public:
    transaction(const prepared_commit& plan, save_file_ops& fs, save_failure_reply& detail)
        : plan_(plan), fs_(fs), detail_(detail) {}

    khaoz_tiles_save_reply run() noexcept;

  private:
    bool step(save_file_step kind, folder_part folder, const entry_name* source = nullptr,
              const entry_name* destination = nullptr, std::optional<region_coord> key = {});
    bool flush_directory(folder_part folder);
    bool write_file(folder_part folder, const entry_name& scratch, std::span<const std::byte> bytes,
                    durability guarantee, std::optional<region_coord> key = {});
    bool recover();
    bool stage();
    bool revision_matches();
    bool publish();
    void clean();
    bool clean_unselected(folder_part folder);
    void describe_failure() noexcept;

    const prepared_commit& plan_;
    save_file_ops& fs_;
    save_failure_reply& detail_;
    khaoz_tiles_save_reply reply_{};
    std::optional<step_failure> failure_;
    std::optional<entry_name> cleanup_failure_name_;
    std::optional<khaoz_tiles_file_revision> conflict_;
};

bool transaction::step(save_file_step kind, folder_part folder, const entry_name* source, const entry_name* destination,
                       std::optional<region_coord> key) {
    const auto result = fs_.execute({kind, folder, source, destination, plan_.guarantee}, {});
    if (kind == save_file_step::promote_region && result.effect == files::rename_effect::replaced)
        ++reply_.promoted;
    if (result.failure) {
        if (!failure_)
            failure_ = step_failure{*result.failure, folder, source, key};
        return false;
    }
    if (kind == save_file_step::remove)
        ++reply_.removed;
    return true;
}

bool transaction::flush_directory(folder_part folder) { return step(save_file_step::flush_directory, folder); }

bool transaction::write_file(folder_part folder, const entry_name& scratch, std::span<const std::byte> bytes,
                             durability guarantee, std::optional<region_coord> key) {
    if (!step(save_file_step::create_file, folder, &scratch, nullptr, key))
        return false;
    const auto write = fs_.execute({save_file_step::write, folder, &scratch, nullptr, guarantee}, bytes);
    if (write.failure) {
        failure_ = step_failure{*write.failure, folder, &scratch, key};
        return false;
    }
    const auto flush = fs_.execute({save_file_step::flush_file, folder, &scratch, nullptr, guarantee}, {});
    if (flush.failure) {
        failure_ = step_failure{*flush.failure, folder, &scratch, key};
        return false;
    }
    return step(save_file_step::seal_file, folder, &scratch, nullptr, key);
}

bool transaction::recover() {
    if (plan_.recovery.empty())
        return true;
    if (plan_.guarantee == durability::local_power_loss &&
        !step(save_file_step::flush_file, folder_part::root, &plan_.manifest_name))
        return false;
    if (!flush_directory(folder_part::root) || !flush_directory(folder_part::regions))
        return false;
    for (const auto& region : plan_.recovery)
        if (!step(save_file_step::promote_region, folder_part::regions, &region.stage, &region.normal, region.key))
            return false;
    return flush_directory(folder_part::regions);
}

bool transaction::stage() {
    if (!plan_.regions_exist && !step(save_file_step::create_directory, folder_part::regions))
        return false;
    for (const auto& region : plan_.writes) {
        const auto bytes = std::as_bytes(std::span(region.bytes));
        if (!write_file(folder_part::regions, region.scratch, bytes, durability::process_exit, region.key) ||
            !step(save_file_step::replace_stage, folder_part::regions, &region.scratch, &region.stage, region.key))
            return false;
    }
    if (!plan_.writes.empty() && !flush_directory(folder_part::regions))
        return false;
    if (!plan_.regions_exist && !flush_directory(folder_part::root))
        return false;
    return plan_.previous.revision.state != KHAOZ_TILES_REVISION_ABSENT ||
           flush_directory(folder_part::created_parents);
}

bool transaction::revision_matches() {
    const auto result = fs_.read(folder_part::root, plan_.manifest_name, {file_limits::manifest_bytes});
    khaoz_tiles_file_revision actual{};
    if (const auto* error = std::get_if<files::error>(&result)) {
        if (error->reason != io_reason::file_missing) {
            failure_ = step_failure{*error, folder_part::root, &plan_.manifest_name, {}};
            return false;
        }
    } else {
        const auto hash = sha256(std::get<files::file_bytes>(result).bytes);
        std::ranges::transform(hash, actual.digest.bytes,
                               [](std::byte value) { return std::to_integer<uint8_t>(value); });
        actual.state = KHAOZ_TILES_REVISION_PRESENT;
    }
    if (same_save_revision(plan_.previous.revision, actual))
        return true;
    conflict_ = actual;
    failure_ = step_failure{manifest_changed, folder_part::root, &plan_.manifest_name, {}};
    return false;
}

bool transaction::publish() {
    if (!write_file(folder_part::root, plan_.manifest_scratch, plan_.next.capture->bytes, plan_.guarantee) ||
        !revision_matches())
        return false;
    reply_.outcome = KHAOZ_TILES_SAVE_UNCERTAIN;
    const auto renamed = fs_.execute({save_file_step::replace_manifest, folder_part::root, &plan_.manifest_scratch,
                                      &plan_.manifest_name, plan_.guarantee},
                                     {});
    if (renamed.failure) {
        if (renamed.effect == files::rename_effect::unchanged)
            reply_.outcome = KHAOZ_TILES_SAVE_REFUSED;
        failure_ = step_failure{*renamed.failure, folder_part::root, &plan_.manifest_name, {}};
        return false;
    }
    if (plan_.guarantee == durability::local_power_loss &&
        !step(save_file_step::flush_file, folder_part::root, &plan_.manifest_name))
        return false;
    if (!flush_directory(folder_part::root))
        return false;
    reply_.outcome = KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS;
    return true;
}

void transaction::clean() {
    for (const auto& region : plan_.writes)
        if (!step(save_file_step::promote_region, folder_part::regions, &region.stage, &region.normal, region.key))
            ++reply_.leftover;
    for (const auto& region : plan_.deletes)
        if (!step(save_file_step::remove, folder_part::regions, &region.name, nullptr, region.key))
            ++reply_.leftover;
    const bool regions_cleaned = clean_unselected(folder_part::regions);
    const bool root_cleaned = clean_unselected(folder_part::root);
    if (!plan_.writes.empty() || !plan_.deletes.empty() || regions_cleaned)
        static_cast<void>(flush_directory(folder_part::regions));
    if (root_cleaned)
        static_cast<void>(flush_directory(folder_part::root));
    if (!failure_)
        reply_.outcome = KHAOZ_TILES_SAVE_SAVED;
}

bool transaction::clean_unselected(folder_part folder) {
    constexpr std::size_t batch_size = 1024;
    bool changed = false;
    for (;;) {
        std::vector<entry_name> batch;
        const auto listed = fs_.visit(folder, [&](std::u16string_view name, files::entry_kind kind) {
            if (kind != files::entry_kind::file)
                return true;
            bool obsolete = save_scratch_entry(folder, name);
            const auto region = folder == folder_part::regions ? save_region_entry(name) : std::nullopt;
            if (region && region->exact && !region->staged_hash.empty()) {
                const auto* row = required_row(plan_.next.content).find_region(region->key.rx, region->key.rz);
                const auto selected = row ? spelled_text(text_ref(row->hash)) : std::string{};
                obsolete = !std::ranges::equal(selected, region->staged_hash, [](char lhs, char16_t rhs) {
                    if (lhs >= 'A' && lhs <= 'F')
                        lhs = static_cast<char>(lhs + ('a' - 'A'));
                    return static_cast<char16_t>(static_cast<unsigned char>(lhs)) == rhs;
                });
            }
            if (obsolete)
                batch.push_back(engine_file_name(name));
            return batch.size() < batch_size;
        });
        if (const auto* error = std::get_if<files::error>(&listed)) {
            if (!failure_)
                failure_ = step_failure{*error, folder, nullptr, {}};
            return changed;
        }
        bool blocked = false;
        for (auto& name : batch) {
            const bool had_failure = failure_.has_value();
            if (step(save_file_step::remove, folder, &name)) {
                changed = true;
                continue;
            }
            if (!had_failure && failure_) {
                cleanup_failure_name_ = std::move(name);
                failure_->name = &*cleanup_failure_name_;
            }
            blocked = true;
            ++reply_.leftover;
        }
        if (blocked || batch.size() < batch_size)
            return changed;
    }
}

void transaction::describe_failure() noexcept {
    if (!failure_)
        return;
    auto& reply = reply_.refusal;
    try {
        const auto& name = failure_->name ? *failure_->name : plan_.manifest_name;
        if (conflict_)
            detail_.publish_conflict(reply, plan_.previous.revision, *conflict_, name);
        else
            detail_.publish_io(reply, failure_->error, failure_->folder, name, failure_->key);
    } catch (...) {
        reply.present = reply.has_reason = 1;
        reply.family = KHAOZ_TILES_FAMILY_WORLD;
        reply.reason = conflict_ ? KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK : KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED;
    }
}

khaoz_tiles_save_reply transaction::run() noexcept {
    try {
        if (revision_matches() && recover() && stage() && publish())
            clean();
    } catch (...) {
        if (!failure_)
            failure_ = step_failure{
                {io_reason::io, files::operation::write, 0, {}, {}}, folder_part::root, &plan_.manifest_name, {}};
    }
    describe_failure();
    return reply_;
}

} // namespace

khaoz_tiles_save_reply commit_files(const prepared_commit& plan, save_file_ops& files) noexcept {
    khaoz_tiles_save_reply refused{};
    refused.refusal.present = refused.refusal.has_reason = 1;
    refused.refusal.family = KHAOZ_TILES_FAMILY_WORLD;
    refused.refusal.reason = KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED;
    try {
        save_failure_reply detail(plan.directory);
        if (detail.reserve() != KHAOZ_OK)
            return refused;
        return transaction(plan, files, detail).run();
    } catch (...) {
        return refused;
    }
}

} // namespace khaoz::worlddata::tiles
