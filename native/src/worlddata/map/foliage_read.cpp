#include "foliage_read.hpp"

#include "../common/base64.hpp"
#include "common/fp_scope.hpp"
#include "map_text.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>
#include <tuple>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map::foliage {
namespace {

constexpr std::array<std::string_view, 3> set_names{"payloadVersion", "layers", "packs"};
constexpr std::array<std::string_view, 3> chunk_names{"x", "z", "density"};

void read_chunk(layer& result, const json_value& value, location at, const values& read, std::size_t index) {
    const object fields(value, at, chunk_names);
    const coord key{read.integer(fields[0], at.property("x")), read.integer(fields[1], at.property("z"))};
    at.key = key;
    at = at.property("density");
    if (fields[2].kind() != json_kind::string)
        at.reject(reason::schema_value_required);
    const auto raw = fields[2].string();
    constexpr auto max_token_bytes = 6 * max_density_token_chars + 2;
    const auto bytes = encoded_text_size(raw);
    if (bytes > max_token_bytes)
        khaoz::worlddata::map::reject(at.error(reason::work_capacity_exceeded)
                                          .budget("density token UTF-8 bytes")
                                          .actual_byte_count(static_cast<std::int64_t>(bytes))
                                          .limit(max_token_bytes));
    std::string decoded;
    const auto text = text_view(raw, decoded);
    const auto units = utf16_length(text);
    if (units > max_density_token_chars)
        khaoz::worlddata::map::reject(at.error(reason::work_capacity_exceeded)
                                          .budget("density token characters")
                                          .actual_count(static_cast<std::int64_t>(units))
                                          .limit(max_density_token_chars));
    std::vector<std::byte> density_data;
    if (!decode_base64(text, density_data))
        at.reject(reason::schema_base64_malformed);
    if (density_data.size() != density_bytes)
        khaoz::worlddata::map::reject(at.error(reason::schema_array_length_mismatch)
                                          .actual_byte_count(static_cast<std::int64_t>(density_data.size()))
                                          .expected_byte_count(density_bytes));
    if (encode_base64(density_data) != text)
        at.reject(reason::schema_base64_malformed);
    result.chunks.push_back({key, sha256(density_data), index});
    std::ranges::copy(density_data, result.densities.emplace_back().begin());
}

} // namespace

bool before(coord left, coord right) noexcept { return std::tie(left.z, left.x) < std::tie(right.z, right.x); }

bool block::has_repeated_chunks() const noexcept {
    return std::ranges::any_of(layers, [](const layer& row) {
        return std::ranges::adjacent_find(row.chunks, std::ranges::equal_to{}, &chunk::key) != row.chunks.end();
    });
}

std::string_view block::intern(std::string_view value) {
    const auto found = text_.lower_bound(value);
    if (found != text_.end() && *found == value)
        return *found;
    return *text_.emplace_hint(found, value);
}

void read_inline_chunks(layer& result, const json_value& array, std::size_t count, const location& at,
                        const values& read) {
    result.chunks.reserve(count);
    array.for_each_element([&](std::size_t index, const json_value& value) {
        read_chunk(result, value, at.item("chunks", index), read, index);
    });
    std::ranges::sort(result.chunks, [](const chunk& left, const chunk& right) {
        if (left.key == right.key)
            return left.index < right.index;
        return before(left.key, right.key);
    });
}

std::unique_ptr<const block> read(const json_value& value, bool stored, std::size_t section_ceiling) {
    const location at;
    if (stored)
        require_object(value, at);
    else if (value.kind() == json_kind::null)
        at.reject(reason::foliage_section_null);
    const auto bytes = compact_byte_count(value);
    if (bytes > section_ceiling)
        khaoz::worlddata::map::reject(at.error(reason::foliage_section_byte_limit_exceeded)
                                          .actual_byte_count(static_cast<std::int64_t>(bytes))
                                          .limit(static_cast<std::int64_t>(section_ceiling)));
    constexpr std::array<std::string_view, 2> inline_names{"payloadVersion", "layers"};
    const fp::FpScope fp;
    auto result = std::make_unique<block>(stored);
    const values load(fp, *result);
    const auto decode = [&](const auto& fields) {
        load.version(fields[0], at.property("payloadVersion"));
        const auto layer_count = count_array(fields[1], "layers", max_layers, at);
        std::array<layer_counts, max_layers> counts{};
        std::size_t document_chunks = 0;
        fields[1].for_each_element([&](std::size_t index, const json_value& layer_value) {
            const auto here = at.item("layers", index);
            const layer_object layer_fields(layer_value, here);
            load.version(layer_fields[layer_field::payload_version], here.property("payloadVersion"));
            counts[index] = check_lists(layer_fields, here);
            document_chunks += counts[index].chunks;
            if (document_chunks > max_document_chunks)
                khaoz::worlddata::map::reject(
                    here.property("chunks")
                        .error(reason::work_capacity_exceeded)
                        .budget("decoded density bytes per document")
                        .actual_byte_count(static_cast<std::int64_t>(document_chunks) * density_bytes)
                        .limit(std::int64_t{max_document_chunks} * density_bytes));
        });
        result->layers.reserve(layer_count);
        fields[1].for_each_element([&](std::size_t index, const json_value& layer_value) {
            auto here = at.item("layers", index);
            const layer_object layer_fields(layer_value, here);
            auto row = read_layer(layer_fields, counts[index], here, load);
            if (!stored) {
                here.layer_id = row.id;
                read_inline_chunks(row, layer_fields[layer_field::chunks], counts[index].chunks, here, load);
            }
            result->layers.push_back(std::move(row));
        });
        if constexpr (std::is_same_v<std::remove_cvref_t<decltype(fields)>, object<set_names.size()>>)
            read_stored({.layers = fields[1], .packs = fields[2]}, std::span(counts).first(layer_count), *result, load);
    };
    if (stored)
        decode(object(value, at, set_names));
    else
        decode(object(value, at, inline_names));
    return result;
}

} // namespace khaoz::worlddata::map::foliage

namespace khaoz::worlddata::map {

std::unique_ptr<const root_block> read_foliage(const json_value& value, std::string_view) { return foliage::read(value, false); }

std::unique_ptr<const root_block> read_stored_foliage(const json_value& value, std::string_view) { return foliage::read(value, true); }

} // namespace khaoz::worlddata::map
