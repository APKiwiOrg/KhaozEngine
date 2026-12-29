#include "foliage_pack.hpp"

#include "root_surfaces.hpp"

#include <algorithm>
#include <bit>

namespace khaoz::worlddata::map::foliage {
namespace {

using reason = refusal_reason;
constexpr std::string_view magic = "KEFOLPK1";

std::int32_t integer(std::span<const std::byte, 4> bytes) noexcept {
    const auto value = std::to_integer<std::uint32_t>(bytes[0]) | (std::to_integer<std::uint32_t>(bytes[1]) << 8U) |
                       (std::to_integer<std::uint32_t>(bytes[2]) << 16U) |
                       (std::to_integer<std::uint32_t>(bytes[3]) << 24U);
    return std::bit_cast<std::int32_t>(value);
}

coord key_at(std::span<const std::byte> bytes, std::size_t row) noexcept {
    const auto input = bytes.subspan(pack_header_bytes + pack_row_bytes * row);
    return {integer(input.first<4>()), integer(input.subspan<4, 4>())};
}

density_pack_row row_at(std::span<const std::byte> bytes, std::size_t row) noexcept {
    const auto offset = pack_data_offset(row);
    digest256 hash{};
    std::ranges::copy(bytes.subspan(offset - hash.size(), hash.size()), hash.begin());
    return {key_at(bytes, row), hash, std::span<const std::byte, density_bytes>(bytes.data() + offset, density_bytes)};
}

bool valid_axis(std::int32_t value) noexcept { return value >= 0 && value <= 32767; }

refusal row_error(reason code, coord key, std::size_t row) noexcept {
    return refusal(code).foliage_chunk_x(key.x).foliage_chunk_z(key.z).index(static_cast<std::int32_t>(row));
}

std::optional<refusal> check_pack(std::span<const std::byte> bytes) {
    const auto length = bytes.size();
    if (length < pack_header_bytes || length > pack_max_bytes ||
        !std::ranges::equal(bytes.first(magic.size()), std::as_bytes(std::span(magic)))) {
        auto error = refusal(length < pack_header_bytes ? reason::schema_array_length_mismatch
                             : length > pack_max_bytes  ? reason::work_capacity_exceeded
                                                        : reason::schema_malformed);
        error.field_path(length < pack_header_bytes || length > pack_max_bytes ? "ByteLength" : "Magic")
            .actual_byte_count(static_cast<std::int64_t>(length))
            .minimum_integer(pack_header_bytes)
            .maximum_integer(pack_max_bytes);
        if (length > pack_max_bytes)
            error.budget("foliage pack bytes").limit(pack_max_bytes);
        return error;
    }

    const auto count = integer(bytes.subspan<8, 4>());
    const auto size = pack_byte_length(count);
    if (const auto* failed = std::get_if<refusal>(&size))
        return *failed;
    const auto* expected = std::get_if<std::size_t>(&size);
    if (!expected)
        return refusal(reason::schema_malformed);
    if (length != *expected)
        return refusal(reason::schema_array_length_mismatch)
            .field_path("ByteLength")
            .actual_byte_count(static_cast<std::int64_t>(length))
            .expected_byte_count(static_cast<std::int64_t>(*expected))
            .actual_count(count);

    coord prior{-1, -1};
    for (std::size_t index = 0; index < static_cast<std::size_t>(count); ++index) {
        const auto row = row_at(bytes, index);
        const bool x_valid = valid_axis(row.key.x);
        if (!x_valid || !valid_axis(row.key.z))
            return row_error(reason::value_outside_range, row.key, index)
                .field_path(x_valid ? "Key.Z" : "Key.X")
                .actual_integer(x_valid ? row.key.z : row.key.x)
                .minimum_integer(0)
                .maximum_integer(32767);
        if (!before(prior, row.key))
            return row_error(reason::order_invalid, row.key, index).field_path("Key");
        const auto actual = sha256(row.values);
        if (actual != row.sha256) {
            const auto want = hex_text(row.sha256);
            const auto found = hex_text(actual);
            return row_error(reason::digest_mismatch, row.key, index)
                .expected_hash(std::string_view(want))
                .actual_hash(std::string_view(found))
                .digest_kind("foliage density");
        }
        prior = row.key;
    }
    return {};
}

} // namespace

std::variant<std::size_t, refusal> pack_byte_length(std::int32_t count) noexcept {
    if (count < 1 || count > max_chunks) {
        auto error = refusal(count < 1 ? reason::value_outside_range : reason::work_capacity_exceeded);
        error.field_path("Count").actual_count(count).actual_integer(count).minimum_integer(1).maximum_integer(
            max_chunks);
        if (count > max_chunks)
            error.budget("foliage pack chunks").limit(max_chunks);
        return error;
    }
    return pack_header_bytes + static_cast<std::size_t>(count) * pack_row_bytes;
}

density_pack_result density_pack::decode(std::vector<std::byte> bytes) noexcept {
    try {
        if (auto error = check_pack(bytes))
            return std::move(*error);
        return std::shared_ptr<const density_pack>(new density_pack(std::move(bytes)));
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

std::optional<density_pack_row> density_pack::at(std::size_t row) const noexcept {
    if (row >= size())
        return {};
    return row_at(bytes_, row);
}

std::optional<density_pack_row> density_pack::find(coord key) const noexcept {
    std::size_t lo = 0, hi = size();
    while (lo < hi) {
        const auto middle = lo + (hi - lo) / 2;
        if (before(key_at(bytes_, middle), key))
            lo = middle + 1;
        else
            hi = middle;
    }
    const auto row = at(lo);
    return row && row->key == key ? row : std::nullopt;
}

} // namespace khaoz::worlddata::map::foliage
