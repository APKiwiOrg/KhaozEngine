#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_handles.hpp"
#include "tiles_outputs.hpp"
#include "worlddata/tiles/shared_planes.hpp"

#include <cstring>
#include <limits>
#include <memory>
#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

auto& layers() {
    // Never destroyed, because a managed thread can still read a layer while the process runs its exit handlers.
    static auto& table = *new layer_handle_table<const layer_buffer>;
    return table;
}

void* writable_block(layer_buffer& buffer) {
    if (buffer.shape().element_size == 1)
        return buffer.values<uint8_t>().data();
    return buffer.values<uint16_t>().data();
}

/// The rows of a region count the bytes of a layer in 32 bits.
bool fits_a_row(uint32_t element_size, uint32_t count) noexcept {
    return (element_size == 1 || element_size == 2) && count <= std::numeric_limits<uint32_t>::max() / element_size;
}
} // namespace

khaoz_status khaoz::worlddata::tiles::acquire_layer(khaoz_worldstore_token token,
                                                    std::shared_ptr<const layer_buffer>& value) {
    return layers().acquire(token, value);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_tiles_layer_create(uint32_t element_size, uint32_t count, const void* values,
                                                 khaoz_worldstore_token* layer, void** data) {
    const khaoz::fp::FpScope scope;
    const output_range source(static_cast<const uint8_t*>(values), size_t{element_size} * count);
    const bool token_cleared = clear_output(layer, {source, output_range(data)});
    const bool data_cleared = clear_output(data, {source, output_range(layer)});
    if (!token_cleared || !data_cleared || !fits_a_row(element_size, count) || (values && !source.valid))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const auto buffer = std::make_shared<layer_buffer>(layer_shape{element_size, count});
        void* const block = writable_block(*buffer);
        if (source.bytes != 0)
            std::memcpy(block, values, source.bytes);
        const auto status = layers().insert(buffer, *layer);
        if (status == KHAOZ_OK)
            *data = block;
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_layer_release(khaoz_worldstore_token layer) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return layers().erase(layer); });
}

khaoz_status KHAOZ_CALL khaoz_tiles_layer_usage(khaoz_tiles_layer_counts* counts) {
    const khaoz::fp::FpScope scope;
    if (!clear_output(counts, {}))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto usage = measure_layers();
    *counts = {usage.buffers, usage.bytes, usage.holders};
    return KHAOZ_OK;
}
