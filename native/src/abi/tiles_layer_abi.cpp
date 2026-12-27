#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_handles.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/native_block.hpp"

#include <cstring>
#include <memory>
#include <stdexcept>
#include <string_view>
#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

auto& blocks() {
    // Never destroyed, because a managed thread can still read a layer while the process runs its exit handlers.
    static auto& table = *new block_handle_table<const native_block>;
    return table;
}

khaoz_status hand_out(const std::shared_ptr<native_block>& block, khaoz_worldstore_token& token, void*& data) {
    void* const memory = block->data();
    const auto status = blocks().insert(block, token);
    if (status == KHAOZ_OK)
        data = memory;
    return status;
}

khaoz_status make_values(khaoz_tiles_block_kind kind, uint32_t count, const void* values, khaoz_worldstore_token& token,
                         void*& data) {
    const auto block = std::make_shared<native_block>(kind, count);
    if (values && count != 0)
        std::memcpy(block->data(), values, size_t{count} * (kind == KHAOZ_TILES_BLOCK_BYTES ? 1U : 2U));
    return hand_out(block, token, data);
}

khaoz_status make_rows(const sent_rows& sent, khaoz_worldstore_token& token, void*& data) {
    try {
        return hand_out(std::make_shared<native_block>(sent), token, data);
    } catch (const std::invalid_argument& error) {
        khaoz::abi::set_last_error(error.what());
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
}

khaoz_status release_block(khaoz_worldstore_token token) {
    return khaoz::abi::guard([&] { return blocks().erase(token); });
}

khaoz_status count_blocks(khaoz_tiles_layer_counts* counts) noexcept {
    if (!clear_output(counts, {}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto usage = measure_blocks();
    *counts = {usage.blocks, usage.bytes, usage.holders};
    return KHAOZ_OK;
}
} // namespace

khaoz_status khaoz::worlddata::tiles::acquire_block(khaoz_worldstore_token token,
                                                    std::shared_ptr<const native_block>& value) {
    return blocks().acquire(token, value);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_tiles_block_create(uint32_t kind, uint32_t count, const void* values,
                                                 const uint16_t* texts, uint32_t text_units,
                                                 khaoz_worldstore_token* block, void** data) {
    const khaoz::fp::FpScope scope;
    const auto bytes = block_bytes(kind, count, text_units);
    const bool rows = kind == KHAOZ_TILES_BLOCK_OBJECTS || kind == KHAOZ_TILES_BLOCK_MARKERS;
    // Both as bytes, because neither has to be aligned. A size that no block has is not looked at.
    const size_t unit_bytes = bytes ? size_t{text_units} * 2 : 0;
    const void* const texts_at = texts;
    const output_range units(static_cast<const uint8_t*>(texts_at), unit_bytes);
    const output_range source(static_cast<const uint8_t*>(values), bytes ? *bytes - unit_bytes : 0);
    const bool token_cleared = clear_output(block, {source, units, output_range(data)});
    const bool data_cleared = clear_output(data, {source, units, output_range(block)});
    if (!token_cleared || !data_cleared || !bytes)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if ((values && !source.valid) || (texts && !units.valid))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (rows ? (text_units != 0 && !texts) : (texts || text_units != 0))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto wanted = static_cast<khaoz_tiles_block_kind>(kind);
        if (!rows)
            return make_values(wanted, count, values, *block, *data);
        const std::u16string_view sent(static_cast<const char16_t*>(texts_at), text_units);
        return make_rows({wanted, values, count, sent}, *block, *data);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_block_release(khaoz_worldstore_token block) {
    const khaoz::fp::FpScope scope;
    return release_block(block);
}

khaoz_status KHAOZ_CALL khaoz_tiles_block_usage(khaoz_tiles_layer_counts* counts) {
    const khaoz::fp::FpScope scope;
    return count_blocks(counts);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_tiles_layer_create(uint32_t element_size, uint32_t count, const void* values,
                                                 khaoz_worldstore_token* layer, void** data) {
    const khaoz::fp::FpScope scope;
    const output_range source(static_cast<const uint8_t*>(values), size_t{element_size} * count);
    const bool token_cleared = clear_output(layer, {source, output_range(data)});
    const bool data_cleared = clear_output(data, {source, output_range(layer)});
    if (!token_cleared || !data_cleared || (values && !source.valid))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto kind = element_size == 1 ? KHAOZ_TILES_BLOCK_BYTES : KHAOZ_TILES_BLOCK_SHORTS;
    if ((element_size != 1 && element_size != 2) || !block_bytes(kind, count, 0))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&] { return make_values(kind, count, values, *layer, *data); });
}

khaoz_status KHAOZ_CALL khaoz_tiles_layer_release(khaoz_worldstore_token layer) {
    const khaoz::fp::FpScope scope;
    return release_block(layer);
}

khaoz_status KHAOZ_CALL khaoz_tiles_layer_usage(khaoz_tiles_layer_counts* counts) {
    const khaoz::fp::FpScope scope;
    return count_blocks(counts);
}
