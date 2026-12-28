#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "tiles_save_lock.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/file_admission.hpp"
#include "worlddata/tiles/save_plan.hpp"
#include "worlddata/tiles/save_transaction.hpp"
#include "worldstore_tokens.hpp"

#include <atomic>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct save_lock {
    save_lock(std::u16string name, files::locked_folder opened)
        : directory(std::move(name)), folder(std::move(opened)) {}

    std::u16string directory;
    files::locked_folder folder;
    std::atomic_flag active;
};

token_table<save_lock, token_kind::tile_save_lock> locks;

struct unlock_operation {
    explicit unlock_operation(std::atomic_flag& flag) noexcept : active(&flag) {}
    unlock_operation(unlock_operation&& moved) noexcept : active(std::exchange(moved.active, nullptr)) {}
    unlock_operation(const unlock_operation&) = delete;
    unlock_operation& operator=(const unlock_operation&) = delete;
    ~unlock_operation() { end(); }

    void end() noexcept {
        if (auto* flag = std::exchange(active, nullptr))
            flag->clear();
    }

    std::atomic_flag* active;
};

struct save_plan_owner {
    save_plan_owner(std::shared_ptr<save_lock> world, unlock_operation operation, prepared_commit prepared)
        : lock(std::move(world)), reservation(std::move(operation)), data(std::move(prepared)) {}

    std::shared_ptr<save_lock> lock;
    unlock_operation reservation;
    prepared_commit data;
    std::atomic_flag spent;
};

token_table<save_plan_owner, token_kind::tile_save_plan> plans;

struct prepared_tokens {
    khaoz_tiles_save_prepared value{};
    ~prepared_tokens() {
        for (const auto token : {value.plan, value.next_world, value.previous_world})
            if (token != 0)
                khaoz_tiles_release_file(token);
    }
};

bool valid_save_request(const khaoz_tiles_save_version_input& input) noexcept {
    constexpr uint32_t flags = uint32_t{KHAOZ_TILES_SAVE_FORCE} | uint32_t{KHAOZ_TILES_SAVE_REPLACE} |
                               uint32_t{KHAOZ_TILES_SAVE_CREATE} | uint32_t{KHAOZ_TILES_SAVE_HOME} |
                               uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN} | uint32_t{KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN};
    const auto revision_valid = [](const khaoz_tiles_file_revision& revision) {
        return revision.state <= KHAOZ_TILES_REVISION_UNREADABLE && revision.reserved == 0;
    };
    return (input.flags & ~flags) == 0 && revision_valid(input.baseline) && revision_valid(input.uncertain) &&
           ((input.flags & KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN) == 0 ||
            (input.flags & KHAOZ_TILES_SAVE_BASELINE_KNOWN) != 0);
}

khaoz_status prepare_saved_worlds(const save_disk_manifest& next, const save_disk_manifest& previous,
                                  khaoz_tiles_save_prepared& tokens) {
    if (const auto status = store_save_world(next, tokens.next_world); status != KHAOZ_OK)
        return status;
    if (const auto status = store_save_world(previous, tokens.previous_world); status != KHAOZ_OK)
        return status;
    tokens.next_revision = next.revision;
    tokens.previous_revision = previous.revision;
    return KHAOZ_OK;
}

} // namespace

namespace khaoz::worlddata::tiles {

khaoz_status release_save_lock(khaoz_worldstore_token token) {
    const auto status = locks.erase(token);
    return status == KHAOZ_ERROR_WRONG_KIND ? plans.erase(token) : status;
}

khaoz_status read_save_receipt(khaoz_worldstore_token token, uint8_t* destination, uint32_t capacity,
                               uint32_t& required) {
    std::shared_ptr<save_plan_owner> owner;
    if (const auto status = plans.acquire(token, owner); status != KHAOZ_OK)
        return status;
    const auto& bytes = owner->data.receipt;
    required = static_cast<uint32_t>(bytes.size());
    if (capacity < required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    std::ranges::copy(std::as_bytes(std::span(bytes)),
                      std::as_writable_bytes(std::span(destination, bytes.size())).begin());
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles

khaoz_status KHAOZ_CALL khaoz_tiles_lock_world(const khaoz_tiles_file_path* directory, uint32_t create_directory,
                                               khaoz_worldstore_token* locked_world, khaoz_tiles_folder_id* folder,
                                               uint32_t* exclusive, khaoz_tiles_refusal* refusal) {
    if (!clear_product_records(path_ranges(directory), {}, locked_world, folder, exclusive, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(directory); status != KHAOZ_OK)
        return status;
    if (create_directory > 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        auto name = read_file_path(*directory);
        if (!name)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        auto locked = files::locked_folder::acquire(native_file_path(*name), create_directory != 0);
        if (const auto* error = std::get_if<files::error>(&locked)) {
            refusal_detail detail;
            const auto reason = error->reason == files::io_reason::lock_busy
                                    ? KHAOZ_TILES_REASON_WORLD_SAVE_LOCK_BUSY
                                    : KHAOZ_TILES_REASON_WORLD_SAVE_LOCK_UNAVAILABLE;
            const auto status = refuse_file_read(detail, *error, reason, file_source(*name, {}), false);
            return input_result(status, detail, *refusal);
        }
        auto owner = std::make_shared<save_lock>(std::move(*name), std::get<files::locked_folder>(std::move(locked)));
        if (const auto status = locks.insert(owner, *locked_world); status != KHAOZ_OK)
            return status;
        const auto id = owner->folder.identity();
        *folder = {id.volume, id.file_id_low, id.file_id_high};
        *exclusive = owner->folder.exclusive() ? 1U : 0U;
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_plan_version_save(khaoz_worldstore_token locked_world,
                                                      const khaoz_tiles_save_version_input* input,
                                                      khaoz_tiles_save_prepared* prepared,
                                                      khaoz_tiles_refusal* refusal) {
    const std::array inputs{output_range(input), sized_descriptor(input)
                                                     ? output_range(input->changed, input->changed_count)
                                                     : output_range{}};
    if (!clear_product_records(inputs, {}, prepared, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(input); status != KHAOZ_OK)
        return status;
    if (!valid_save_request(*input))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<save_lock> owner;
        if (const auto status = locks.acquire(locked_world, owner); status != KHAOZ_OK)
            return status;
        if (owner->active.test_and_set())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        unlock_operation operation{owner->active};
        std::shared_ptr<const version> snapshot;
        if (const auto status = acquire_leased_version(input->lease, snapshot); status != KHAOZ_OK)
            return status;
        const auto* admission = admission_of(*snapshot);
        if (!admission || admission->lineage != input->expected_lineage) {
            refusal_detail detail;
            detail.admission_reason = admission ? KHAOZ_TILES_WRONG_LINEAGE : KHAOZ_TILES_WRONG_FAMILY;
            return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, detail, *refusal);
        }
        std::unique_ptr<manifest> baseline, uncertain;
        const auto id = owner->folder.identity();
        const khaoz_tiles_folder_id folder{id.volume, id.file_id_low, id.file_id_high};
        if (const auto status = recover_save_world(input->baseline_world, input->baseline, folder, baseline);
            status != KHAOZ_OK)
            return status;
        if (const auto status = recover_save_world(input->uncertain_world, input->uncertain, folder, uncertain);
            status != KHAOZ_OK)
            return status;
        locked_save_file_ops adapter(owner->folder);
        const save_plan_request request{*snapshot, owner->directory, folder,         owner->folder.guarantee(),
                                        *input,    baseline.get(),   uncertain.get()};
        const khaoz::fp::FpScope scope;
        std::optional<prepared_commit> data;
        refusal_detail detail;
        if (const auto status = prepare_version_save(scope, request, adapter, data, detail); status != KHAOZ_OK)
            return input_result(status, detail, *refusal);
        prepared_tokens tokens;
        if (const auto status = prepare_saved_worlds(data->next, data->previous, tokens.value); status != KHAOZ_OK)
            return status;
        auto plan = std::make_shared<save_plan_owner>(owner, std::move(operation), std::move(*data));
        if (const auto status = plans.insert(std::move(plan), tokens.value.plan); status != KHAOZ_OK)
            return status;
        *prepared = std::exchange(tokens.value, {});
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_commit_save(khaoz_worldstore_token plan, khaoz_tiles_save_reply* reply) {
    if (!clear_product_records({}, {}, reply))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<save_plan_owner> owner;
        if (const auto status = plans.acquire(plan, owner); status != KHAOZ_OK)
            return status;
        if (owner->spent.test_and_set())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        {
            locked_save_file_ops adapter(owner->lock->folder);
            *reply = commit_files(owner->data, adapter);
        }
        owner->reservation.end();
        owner->lock.reset();
        return KHAOZ_OK;
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C ABI places the mode after the lock token.
khaoz_status KHAOZ_CALL khaoz_tiles_finish_save(khaoz_worldstore_token locked_world, uint32_t mode,
                                                khaoz_tiles_save_reply* reply) {
    if (!clear_product_records({}, {}, reply) || mode > KHAOZ_TILES_FINISH_VERIFY)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<save_lock> owner;
        if (const auto status = locks.acquire(locked_world, owner); status != KHAOZ_OK)
            return status;
        if (owner->active.test_and_set())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const unlock_operation operation{owner->active};
        locked_save_file_ops adapter(owner->folder);
        khaoz_status status = KHAOZ_OK;
        *reply = finish_recovery({owner->directory, owner->folder.guarantee(), status},
                                 static_cast<khaoz_tiles_finish_mode>(mode), adapter);
        return status;
    });
}
