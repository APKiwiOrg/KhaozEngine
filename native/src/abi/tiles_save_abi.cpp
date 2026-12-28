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

class recovery_files final : public save_file_ops {
  public:
    explicit recovery_files(files::locked_folder& folder) : folder_(folder) {}

    save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept override;
    files::result<files::file_bytes> read(files::folder_part part, const files::entry_name& name,
                                          files::read_limit limit) noexcept override {
        return file_operation([&] { return folder_.read(part, name, limit); }, files::operation::read);
    }
    files::outcome visit(files::folder_part part,
                         const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept override {
        return file_operation([&] { return folder_.visit(part, entry); }, files::operation::list);
    }

  private:
    files::locked_folder& folder_;
};

save_step_result recovery_files::execute(const save_step& step, std::span<const std::byte>) noexcept {
    if (step.kind == save_file_step::promote_region) {
        using rename = files::result<files::rename_result>;
        const auto result =
            file_operation([&]() -> rename { return folder_.promote_region(*step.source, *step.destination); },
                           files::operation::rename);
        if (const auto* effect = std::get_if<files::rename_result>(&result))
            return {effect->effect, effect->failure};
        return {files::rename_effect::unknown, *std::get_if<files::error>(&result)};
    }
    const auto result = file_operation(
        [&]() -> files::outcome {
            switch (step.kind) {
            case save_file_step::flush_file:
                return folder_.flush_existing(step.folder, *step.source, step.guarantee);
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
        recovery_files adapter(owner->folder);
        khaoz_status status = KHAOZ_OK;
        *reply = finish_recovery({owner->directory, owner->folder.guarantee(), status},
                                 static_cast<khaoz_tiles_finish_mode>(mode), adapter);
        return status;
    });
}
