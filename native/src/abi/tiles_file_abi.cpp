#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "tiles_region_shares.hpp"
#include "tiles_save_lock.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/file_text.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/prefab_read.hpp"
#include "worlddata/tiles/region_file.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worlddata/tiles/save_plan.hpp"
#include "worlddata/tiles/world_file.hpp"
#include "worldstore_tokens.hpp"

#include <array>
#include <cstring>
#include <variant>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

using capture_owner = std::shared_ptr<const world_capture>;
struct catalog_file_rows {
    std::string rows;
};
using file_token =
    std::variant<capture_owner, opened_world, verified_region_file, region_block, prefab_file_rows, catalog_file_rows>;
token_table<const file_token, token_kind::tile_file> owners;

khaoz_status file_blob(const file_token& owner, uint32_t kind, std::string_view& bytes) noexcept {
    const auto* capture = std::get_if<capture_owner>(&owner);
    const auto* world = std::get_if<opened_world>(&owner);
    switch (kind) {
    case KHAOZ_TILES_FILE_MANIFEST_BYTES:
        if (!capture && !world)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = file_byte_text(capture ? (*capture)->bytes : world->capture->bytes);
        return KHAOZ_OK;
    case KHAOZ_TILES_FILE_MANIFEST_ROWS:
        if (!world)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = world->rows;
        return KHAOZ_OK;
    case KHAOZ_TILES_FILE_REGION_BYTES: {
        const auto* region_file = std::get_if<verified_region_file>(&owner);
        if (!region_file)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = file_byte_text(region_file->bytes);
        return KHAOZ_OK;
    }
    case KHAOZ_TILES_FILE_PREFAB_ROWS: {
        const auto* prefab = std::get_if<prefab_file_rows>(&owner);
        if (!prefab)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = prefab->rows;
        return KHAOZ_OK;
    }
    case KHAOZ_TILES_FILE_CATALOG_ROWS: {
        const auto* catalog = std::get_if<catalog_file_rows>(&owner);
        if (!catalog)
            return KHAOZ_ERROR_WRONG_KIND;
        bytes = catalog->rows;
        return KHAOZ_OK;
    }
    case KHAOZ_TILES_FILE_SAVE_RECEIPT:
        return KHAOZ_ERROR_WRONG_KIND;
    default:
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
}

struct region_file_request {
    const khaoz_tiles_file_path* directory;
    khaoz_tiles_region_coord key;
    const khaoz_tiles_text_view* hash;
};

template <class Deliver>
khaoz_status open_region_file(const region_file_request& request, khaoz_worldstore_token* token, uint32_t* used_staged,
                              khaoz_tiles_refusal* refusal, Deliver deliver) {
    const auto ranges = path_ranges(request.directory);
    const std::array inputs{ranges[0], ranges[1], output_range(request.hash),
                            valid_span(request.hash, 1) ? text_buffer(*request.hash) : output_range{}};
    if (!clear_product_records(inputs, {}, token, used_staged, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(request.directory); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto path = read_file_path(*request.directory);
        if (!path)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::optional<std::u16string> hash;
        if (request.hash->present == 0) {
            if (request.hash->count != 0 ||
                !std::ranges::all_of(request.hash->reserved, [](uint8_t byte) { return byte == 0; }))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        } else {
            hash = read_file_text(*request.hash);
            if (!hash)
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        verified_region_file bytes;
        refusal_detail failure;
        const region_coord coord{request.key.rx, request.key.rz};
        if (const auto status = read_region_file(*path, coord, hash, bytes, failure); status != KHAOZ_OK)
            return input_result(status, failure, *refusal);
        const auto staged = bytes.staged;
        const auto status = deliver(coord, std::move(bytes), *token, *refusal);
        if (status == KHAOZ_OK && !refusal->present)
            *used_staged = staged ? 1U : 0U;
        return status;
    });
}

struct file_open_policy {
    std::uint64_t byte_limit;
    khaoz_tiles_refusal_reason read_reason;
    bool raw_bytes;
};

template <class Rows>
khaoz_status open_detached_file(const khaoz_tiles_file_path* path, khaoz_worldstore_token* token,
                                khaoz_tiles_refusal* refusal, file_open_policy policy,
                                khaoz_status (*parse)(manifest_input, Rows&, refusal_detail&)) {
    const auto inputs = path_ranges(path);
    if (!clear_product_records(inputs, {}, token, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(path); status != KHAOZ_OK)
        return status;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto caller_path = read_file_path(*path);
        if (!caller_path)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto source = file_source(*caller_path, {});
        auto read = files::read_file(native_file_path(*caller_path), policy.byte_limit);
        refusal_detail failure;
        if (const auto* error = std::get_if<files::read_failure>(&read))
            return input_result(refuse_file_read(failure, *error, policy.read_reason, source, policy.raw_bytes),
                                failure, *refusal);
        const auto bytes = file_byte_text(std::get<std::vector<std::byte>>(read));
        const auto decoded = policy.raw_bytes ? file_text_snapshot(bytes) : decode_file_text(bytes);
        const manifest_input input{manifest_input_tag::original, text_view(decoded), source};
        if (input.utf8.size() > file_limits::mib) {
            if (const auto status = check_json_budget(input, failure); status != KHAOZ_OK)
                return input_result(status, failure, *refusal);
        }
        Rows rows;
        if (const auto status = parse(input, rows, failure); status != KHAOZ_OK)
            return input_result(status, failure, *refusal);
        return owners.insert(std::make_shared<const file_token>(std::move(rows)), *token);
    });
}

khaoz_status read_catalog_file(manifest_input input, catalog_file_rows& result, refusal_detail& refusal) {
    const khaoz::fp::FpScope scope;
    catalog_block catalog;
    const catalog_source source{input.utf8, input.source_name, true, false};
    if (const auto status = parse_catalog(scope, source, catalog, refusal); status != KHAOZ_OK)
        return status;
    result.rows = encode_catalog_rows(catalog);
    return KHAOZ_OK;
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
        if (kind == KHAOZ_TILES_FILE_SAVE_RECEIPT)
            return read_save_receipt(owner, destination, capacity, *required);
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

namespace khaoz::worlddata::tiles {

khaoz_status store_save_world(const save_disk_manifest& world, khaoz_worldstore_token& token) {
    if (!world.content)
        return KHAOZ_OK;
    return owners.insert(
        std::make_shared<const file_token>(opened_world{world.capture, encode_manifest_rows(*world.content)}), token);
}

khaoz_status recover_save_world(khaoz_worldstore_token token, const khaoz_tiles_file_revision& revision,
                                khaoz_tiles_folder_id folder, std::unique_ptr<manifest>& decoded) {
    if (token == 0)
        return KHAOZ_OK;
    std::shared_ptr<const file_token> owner;
    if (const auto status = owners.acquire(token, owner); status != KHAOZ_OK)
        return status;
    const auto* world = std::get_if<opened_world>(owner.get());
    if (!world)
        return KHAOZ_ERROR_WRONG_KIND;
    const auto identity = world->capture->folder;
    if (identity.volume != folder.volume || identity.file_id_low != folder.file_id_low ||
        identity.file_id_high != folder.file_id_high || !same_save_revision(world->capture->revision, revision))
        return KHAOZ_ERROR_WRONG_OWNER;
    auto result = std::make_unique<manifest>();
    if (!decode_manifest_rows(world->rows, *result))
        return KHAOZ_ERROR_INTERNAL;
    decoded = std::move(result);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles

khaoz_status KHAOZ_CALL khaoz_tiles_release_file(khaoz_worldstore_token token) {
    return khaoz::abi::guard([&] {
        const auto saved = release_save_lock(token);
        return saved == KHAOZ_ERROR_WRONG_KIND ? owners.erase(token) : saved;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_region_file(const khaoz_tiles_file_path* directory,
                                                     khaoz_tiles_region_coord key,
                                                     const khaoz_tiles_text_view* expected_hash,
                                                     khaoz_worldstore_token* bytes, uint32_t* used_staged,
                                                     khaoz_tiles_refusal* refusal) {
    return open_region_file(
        {directory, key, expected_hash}, bytes, used_staged, refusal,
        [](region_coord, verified_region_file&& verified, khaoz_worldstore_token& token, khaoz_tiles_refusal&) {
            return owners.insert(std::make_shared<const file_token>(std::move(verified)), token);
        });
}

khaoz_status KHAOZ_CALL khaoz_tiles_load_file_region(const khaoz_tiles_file_path* directory,
                                                     khaoz_tiles_region_coord key,
                                                     const khaoz_tiles_text_view* expected_hash,
                                                     int32_t live_plane_count, khaoz_worldstore_token* region,
                                                     uint32_t* used_staged, khaoz_tiles_refusal* refusal) {
    return open_region_file({directory, key, expected_hash}, region, used_staged, refusal,
                            [&](region_coord coord, verified_region_file&& verified, khaoz_worldstore_token& token,
                                khaoz_tiles_refusal& rejected) -> khaoz_status {
                                const auto text = file_byte_text(verified.bytes);
                                refusal_detail failure;
                                if (text.size() > file_limits::mib) {
                                    if (const auto budget = check_json_budget(
                                            {manifest_input_tag::original, text, verified.source}, failure);
                                        budget != KHAOZ_OK) {
                                        failure.rx = coord.rx;
                                        failure.rz = coord.rz;
                                        return input_result(budget, failure, rejected);
                                    }
                                }
                                const khaoz::fp::FpScope fp;
                                region_block body;
                                if (const auto status = decode_region_body(fp, {text, verified.source, coord, true},
                                                                           live_plane_count, body, failure);
                                    status != KHAOZ_OK)
                                    return input_result(status, failure, rejected);
                                return owners.insert(std::make_shared<const file_token>(std::move(body)), token);
                            });
}

khaoz_status KHAOZ_CALL khaoz_tiles_share_region(khaoz_worldstore_token region, khaoz_tiles_shared_plane* planes,
                                                 uint32_t plane_capacity, khaoz_tiles_shared_region* shared,
                                                 khaoz_tiles_refusal* refusal) {
    const output_range slots(planes, plane_capacity);
    const std::array outputs{slots};
    const bool valid = clear_product_records({}, outputs, shared, refusal);
    if (slots.valid && plane_capacity != 0 && !slots.intersects(output_range(shared)) &&
        !slots.intersects(output_range(refusal)))
        std::ranges::fill(std::span(planes, plane_capacity), khaoz_tiles_shared_plane{});
    if (!valid)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const file_token> owner;
        if (const auto status = owners.acquire(region, owner); status != KHAOZ_OK)
            return status;
        const auto* body = std::get_if<region_block>(owner.get());
        if (!body)
            return KHAOZ_ERROR_WRONG_KIND;
        return share_file_region(*body, {planes, plane_capacity}, *shared);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_open_prefab(const khaoz_tiles_file_path* path, khaoz_worldstore_token* prefab,
                                                khaoz_tiles_refusal* refusal) {
    return open_detached_file(path, prefab, refusal,
                              {file_limits::prefab_bytes, KHAOZ_TILES_REASON_PREFAB_READ_FAILED, true}, parse_prefab);
}

khaoz_status KHAOZ_CALL khaoz_tiles_open_catalog(const khaoz_tiles_file_path* path, khaoz_worldstore_token* catalog,
                                                 khaoz_tiles_refusal* refusal) {
    return open_detached_file(path, catalog, refusal,
                              {file_limits::catalog_bytes, KHAOZ_TILES_REASON_CATALOG_READ_FAILED, false},
                              read_catalog_file);
}
