#include "wire.hpp"

#include "abi/utf8.hpp"

#include <string_view>

namespace khaoz::worlddata::tiles {

namespace {

uint32_t take_u32(std::span<const uint8_t>& bytes) noexcept {
    uint32_t value = 0;
    for (unsigned i = 0; i < sizeof(value); ++i)
        value |= uint32_t{bytes[i]} << (8u * i);
    bytes = bytes.subspan(sizeof(value));
    return value;
}

bool valid_rows(std::span<const uint8_t> bytes) noexcept {
    if (bytes.size() < sizeof(uint32_t))
        return false;
    const auto count = take_u32(bytes);
    for (uint32_t i = 0; i < count; ++i) {
        if (bytes.size() < sizeof(uint32_t))
            return false;
        const auto row_bytes = take_u32(bytes);
        if (row_bytes > bytes.size())
            return false;
        bytes = bytes.subspan(row_bytes);
    }
    return bytes.empty();
}

} // namespace

bool overlaps(std::span<const uint8_t> first, const uint32_t* second) noexcept {
    if (first.empty())
        return false;
    const auto start = std::bit_cast<std::uintptr_t>(first.data());
    const auto word = std::bit_cast<std::uintptr_t>(second);
    return start < word + sizeof(*second) && word < start + first.size();
}

khaoz_status byte_view(const khaoz_tiles_byte_view* input, std::span<const uint8_t>& bytes) noexcept {
    if (!valid_span(input, 1) || input->byte_size != sizeof(*input))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (input->abi_version != KHAOZ_NATIVE_ABI_VERSION)
        return KHAOZ_ERROR_UNSUPPORTED;
    if (input->reserved != 0 || !valid_span(input->bytes, input->count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    bytes = {input->bytes, input->count};
    return KHAOZ_OK;
}

bool valid_payload(uint8_t type, bool present, std::span<const uint8_t> bytes) noexcept {
    const auto count = bytes.size();
    if (!present && count != 0)
        return false;
    switch (type) {
    case KHAOZ_TILES_WIRE_BOOL:
        return !present || (count == 1 && bytes[0] <= 1);
    case KHAOZ_TILES_WIRE_U16:
        return !present || count == 2;
    case KHAOZ_TILES_WIRE_I32:
    case KHAOZ_TILES_WIRE_F32:
        return !present || count == 4;
    case KHAOZ_TILES_WIRE_I64:
    case KHAOZ_TILES_WIRE_REGION_COORD:
        return !present || count == 8;
    case KHAOZ_TILES_WIRE_TILE_COORD:
        return !present || count == 12;
    case KHAOZ_TILES_WIRE_UTF8:
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The UTF-8 validator takes a char view.
        return bytes.empty() || abi::valid_utf8({reinterpret_cast<const char*>(bytes.data()), count});
    case KHAOZ_TILES_WIRE_RAW_UTF16_LE:
        return count % 2 == 0;
    case KHAOZ_TILES_WIRE_BYTES:
        return true;
    case KHAOZ_TILES_WIRE_ROWS:
        return !present || valid_rows(bytes);
    default:
        return false;
    }
}

} // namespace khaoz::worlddata::tiles
