#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/world_file.hpp"
#include "worldstore_tokens.hpp"

#include <array>
#include <cstring>
#include <variant>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

using capture_owner = std::shared_ptr<const world_capture>;
using file_token = std::variant<capture_owner, opened_world>;
token_table<const file_token, token_kind::tile_file> owners;

khaoz_status file_blob(const file_token& owner, uint32_t kind, std::string_view& bytes) noexcept {
    const auto* capture = std::get_if<capture_owner>(&owner);
    const auto* world = std::get_if<opened_world>(&owner);
    switch (kind) {
    case KHAOZ_TILES_FILE_MANIFEST_BYTES:
        bytes = file_byte_text(capture ? (*capture)->bytes : world->capture->bytes);
        return KHAOZ_OK;
    case KHAOZ_TILES_FILE_MANIFEST_ROWS:
        if (!world)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = world->rows;
        return KHAOZ_OK;
    case KHAOZ_TILES_FILE_REGION_BYTES:
    case KHAOZ_TILES_FILE_PREFAB_ROWS:
    case KHAOZ_TILES_FILE_CATALOG_ROWS:
    case KHAOZ_TILES_FILE_SAVE_RECEIPT:
        return KHAOZ_ERROR_WRONG_KIND;
    default:
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_capture_world(const khaoz_tiles_file_path* directory,
                                                  khaoz_worldstore_token* capture, khaoz_tiles_refusal* refusal) {
    const auto inputs = path_ranges(directory);
    if (!clear_product_records(inputs, {}, capture, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(directory); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto caller_path = read_file_path(*directory);
        if (!caller_path)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        auto captured = std::make_shared<world_capture>();
        refusal_detail failure;
        if (const auto status = capture_world(*caller_path, *captured, failure); status != KHAOZ_OK)
            return input_result(status, failure, *refusal);
        return owners.insert(std::make_shared<const file_token>(std::move(captured)), *capture);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_open_world(khaoz_worldstore_token capture,
                                               const khaoz_tiles_byte_view* migrated_utf8,
                                               khaoz_worldstore_token* world, khaoz_tiles_file_world_info* info,
                                               khaoz_tiles_refusal* refusal) {
    const std::array inputs{migrated_utf8 ? output_range(migrated_utf8) : output_range{},
                            sized_descriptor(migrated_utf8) ? output_range(migrated_utf8->bytes, migrated_utf8->count)
                                                            : output_range{}};
    if (!clear_product_records(inputs, {}, world, info, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::optional<std::string_view> migrated;
        if (migrated_utf8) {
            std::span<const uint8_t> bytes;
            if (const auto status = byte_view(migrated_utf8, bytes); status != KHAOZ_OK)
                return status;
            migrated = file_byte_text(std::as_bytes(bytes));
        }
        std::shared_ptr<const file_token> owner;
        if (const auto status = owners.acquire(capture, owner); status != KHAOZ_OK)
            return status;
        const auto* captured = std::get_if<capture_owner>(owner.get());
        if (!captured)
            return KHAOZ_ERROR_WRONG_KIND;
        opened_world opened{*captured, {}};
        const khaoz::fp::FpScope fp;
        khaoz_tiles_file_world_info result{};
        refusal_detail failure;
        if (const auto status = open_world(fp, opened, migrated, result, failure); status != KHAOZ_OK)
            return input_result(status, failure, *refusal);
        if (const auto status = owners.insert(std::make_shared<const file_token>(std::move(opened)), *world);
            status != KHAOZ_OK)
            return status;
        *info = result;
        return KHAOZ_OK;
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C ABI places the data kind after its owner.
khaoz_status KHAOZ_CALL khaoz_tiles_file_data(khaoz_worldstore_token owner, uint32_t kind, uint8_t* destination,
                                              uint32_t capacity, uint32_t* required) {
    const std::array outputs{output_range(destination, capacity)};
    if (!clear_product_records({}, outputs, required))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const file_token> value;
        if (const auto status = owners.acquire(owner, value); status != KHAOZ_OK)
            return status;
        std::string_view bytes;
        if (const auto status = file_blob(*value, kind, bytes); status != KHAOZ_OK)
            return status;
        if (bytes.size() > UINT32_MAX)
            return KHAOZ_ERROR_UNSUPPORTED;
        *required = static_cast<uint32_t>(bytes.size());
        if (capacity < *required)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        if (!bytes.empty())
            std::memcpy(destination, bytes.data(), bytes.size());
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_file(khaoz_worldstore_token token) {
    return khaoz::abi::guard([&] { return owners.erase(token); });
}
