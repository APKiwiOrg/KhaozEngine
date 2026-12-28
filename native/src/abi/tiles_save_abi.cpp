#include "abi_guard.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "tiles_save_lock.hpp"
#include "worlddata/tiles/file_admission.hpp"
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
    std::atomic_flag& active;
    ~unlock_operation() { active.clear(); }
};

} // namespace

namespace khaoz::worlddata::tiles {

khaoz_status release_save_lock(khaoz_worldstore_token token) { return locks.erase(token); }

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

khaoz_status KHAOZ_CALL khaoz_tiles_plan_version_save(khaoz_worldstore_token,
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
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status KHAOZ_CALL khaoz_tiles_commit_save(khaoz_worldstore_token, khaoz_tiles_save_reply* reply) {
    static_cast<void>(clear_product_records({}, {}, reply));
    return KHAOZ_ERROR_INVALID_ARGUMENT;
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
