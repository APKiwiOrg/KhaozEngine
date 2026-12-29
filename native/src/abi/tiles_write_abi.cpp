#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_file_io.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/file_admission.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/handover.hpp"
#include "worlddata/tiles/prefab_save.hpp"
#include "worlddata/tiles/prefab_write.hpp"
#include "worlddata/tiles/region_write.hpp"

#include <array>
#include <cstring>
#include <span>
#include <string_view>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

std::array<output_range, 2> rows_input(const khaoz_tiles_byte_view* rows) noexcept {
    return {output_range(rows), sized_descriptor(rows) ? output_range(rows->bytes, rows->count) : output_range{}};
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_tiles_save_prefab(const khaoz_tiles_file_path* path, const khaoz_tiles_byte_view* rows,
                                                khaoz_tiles_save_reply* reply) {
    const auto name_ranges = path_ranges(path);
    const auto value_ranges = rows_input(rows);
    const std::array inputs{name_ranges[0], name_ranges[1], value_ranges[0], value_ranges[1]};
    if (!clear_product_records(inputs, {}, reply))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(path); status != KHAOZ_OK)
        return status;
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto name = read_file_path(*path);
        if (!name)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::span<const std::uint8_t> bytes;
        if (const auto status = byte_view(rows, bytes); status != KHAOZ_OK)
            return status;
        constexpr auto row_limit = 2 * file_limits::prefab_bytes + 16 * file_limits::json_tokens;
        if (bytes.size() > row_limit) {
            refusal_detail detail;
            const auto code = refuse_file_limit(detail, file_source(*name, {}), {"rowBytes", bytes.size(), row_limit});
            return input_result(code, detail, reply->refusal);
        }
        prefab value;
        const void* data = bytes.data();
        if (!decode_prefab_rows(std::string_view(static_cast<const char*>(data), bytes.size()), value))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        return save_prefab_file(*name, value, *reply);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_hash_region_blocks(const khaoz_tiles_region_blocks* region,
                                                       khaoz_tiles_digest256* digest, khaoz_tiles_refusal* refusal) {
    const bool readable = valid_span(region, 1);
    const std::array inputs{output_range(region),
                            readable ? output_range(region->planes, region->plane_count) : output_range{},
                            readable ? text_buffer(region->hash) : output_range{}};
    if (!clear_product_records(inputs, {}, digest, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        region_block body;
        if (const auto status = share_loaded_region(*region, body); status != KHAOZ_OK)
            return status;
        const auto hash = hash_region_text(body);
        std::memcpy(digest->bytes, hash.data(), hash.size());
        return KHAOZ_OK;
    });
}
