#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/prefab_write.hpp"
#include "worlddata/tiles/region_write.hpp"

#include <array>
#include <cstring>
#include <memory>
#include <span>
#include <string>
#include <string_view>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

struct file_outputs {
    std::uint8_t* dst;
    std::uint32_t capacity;
    khaoz_tiles_file_info* info;
    khaoz_tiles_refusal* refusal;
    bool region_digest = false;

    [[nodiscard]] bool clear(std::span<const output_range> inputs) const noexcept {
        const std::array destinations{output_range(dst, capacity)};
        return clear_product_records(inputs, destinations, info, refusal);
    }
};

/// Hands out the text that a write makes, or why it refuses to.
template <class Write> khaoz_status deliver_file(const file_outputs& out, const Write& write) {
    refusal_detail error;
    std::string text;
    try {
        text = write(error);
    } catch (const write_refused&) {
        return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, *out.refusal);
    } catch (const invalid_manifest_row&) {
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    const void* data = text.data();
    const std::span bytes(static_cast<const std::uint8_t*>(data), text.size());
    const auto status =
        copy_product({product_array(bytes, out.dst, out.capacity, {out.info->written, out.info->required})});
    if (status == KHAOZ_OK && out.region_digest) {
        const auto hash = sha256(std::as_bytes(bytes));
        std::memcpy(out.info->sha256.bytes, hash.data(), hash.size());
    }
    return status;
}

/// The same for a file of a leased version.
template <class Write>
khaoz_status deliver_world_file(khaoz_worldstore_token lease, const file_outputs& out, const Write& write) {
    std::shared_ptr<const version> snapshot;
    if (const auto status = acquire_leased_version(lease, snapshot); status != KHAOZ_OK)
        return status;
    const auto status = deliver_file(out, [&](refusal_detail& error) { return write(*snapshot, error); });
    if (out.info->required != 0)
        out.info->lineage = admission_of(*snapshot)->lineage;
    return status;
}

std::array<output_range, 2> rows_input(const khaoz_tiles_byte_view* rows) noexcept {
    return {output_range(rows), sized_descriptor(rows) ? output_range(rows->bytes, rows->count) : output_range{}};
}

template <class Rows, class Decode>
khaoz_status read_rows(const khaoz_tiles_byte_view* input, Rows& rows, const Decode& decode) {
    std::span<const std::uint8_t> bytes;
    if (const auto status = byte_view(input, bytes); status != KHAOZ_OK)
        return status;
    const void* data = bytes.data();
    return decode(std::string_view(static_cast<const char*>(data), bytes.size()), rows) ? KHAOZ_OK
                                                                                        : KHAOZ_ERROR_INVALID_ARGUMENT;
}
} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_write_region(khaoz_worldstore_token lease, khaoz_tiles_region_coord key,
                                                 std::uint8_t* dst, std::uint32_t capacity, khaoz_tiles_file_info* info,
                                                 khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const file_outputs out{dst, capacity, info, refusal, true};
        if (!out.clear({}))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return deliver_world_file(lease, out, [&](const version& snapshot, refusal_detail& error) {
            return write_region_file(snapshot, {key.rx, key.rz}, error);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_write_manifest(khaoz_worldstore_token lease, const khaoz_tiles_byte_view* rows,
                                                   std::uint8_t* dst, std::uint32_t capacity,
                                                   khaoz_tiles_file_info* info, khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const file_outputs out{dst, capacity, info, refusal};
        if (!out.clear(rows_input(rows)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        save_rows known;
        if (const auto status = read_rows(rows, known, decode_save_rows); status != KHAOZ_OK)
            return status;
        return deliver_world_file(lease, out, [&](const version& snapshot, refusal_detail& error) {
            return write_manifest_file(snapshot, known, error);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_write_prefab(const khaoz_tiles_byte_view* rows, std::uint8_t* dst,
                                                 std::uint32_t capacity, khaoz_tiles_file_info* info,
                                                 khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const file_outputs out{dst, capacity, info, refusal};
        if (!out.clear(rows_input(rows)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        prefab value;
        if (const auto status = read_rows(rows, value, decode_prefab_rows); status != KHAOZ_OK)
            return status;
        return deliver_file(out, [&](refusal_detail& error) { return write_prefab_file(value, error); });
    });
}
