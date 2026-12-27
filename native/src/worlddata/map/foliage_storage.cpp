#include "foliage_read.hpp"

#include "patch_text.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <map>
#include <set>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::foliage {
namespace {

constexpr std::array<std::string_view, 2> coord_names{"x", "z"};
constexpr std::array<std::string_view, 5> pack_names{"layerId", "region", "payloadSha256", "chunkCount", "byteLength"};
constexpr std::array<std::string_view, 8> stored_names{"layerId", "x",      "z",          "ownerRegion",
                                                       "regions", "sha256", "packSha256", "dataOffset"};
constexpr std::int32_t pack_header_bytes = 12;
constexpr std::int32_t pack_record_bytes = 1064;
constexpr std::int32_t pack_density_offset = 52;
const location stored_at{"$.foliage", {}, {}, {}, false};

coord read_coord(const json_value& value, const values& read) {
    const object fields(value, stored_at, coord_names);
    return {read.integer(fields[0], stored_at), read.integer(fields[1], stored_at)};
}

pack read_pack(const json_value& value, const values& read, std::size_t index) {
    const object fields(value, stored_at, pack_names);
    return {read.text(fields[0], stored_at),    read_coord(fields[1], read),        read.text(fields[2], stored_at),
            read.integer(fields[3], stored_at), read.integer(fields[4], stored_at), index};
}

struct advertised_chunk {
    coord key;
    std::string_view sha256;
};

void read_advertised(layer& row, const json_value& array, std::size_t count, const values& read) {
    std::vector<advertised_chunk> digests;
    digests.reserve(count);
    row.stored_chunks.reserve(count);
    row.chunks.reserve(count);
    array.for_each_element([&](std::size_t, const json_value& value) {
        const object fields(value, stored_at, stored_names);
        const auto id = read.text(fields[0], stored_at);
        if (id != row.id)
            surface_detail::reject_surface(
                refusal(reason::authored_value_mismatch).layer_id(row.id).actual_text(id).field_path("layerId"));
        const coord key{read.integer(fields[1], stored_at), read.integer(fields[2], stored_at)};
        const auto region_count = count_array(fields[4], "regions", max_regions, stored_at);
        auto regions = read_rows(fields[4], region_count,
                                 [&](const json_value& item, std::size_t) { return read_coord(item, read); });
        const auto hash = read.text(fields[5], stored_at);
        row.stored_chunks.push_back({read_coord(fields[3], read), std::move(regions), read.text(fields[6], stored_at),
                                     read.integer(fields[7], stored_at)});
        digests.push_back({key, hash});
    });

    const auto coord_less = [](coord left, coord right) { return before(left, right); };
    std::set<coord, decltype(coord_less)> keys(coord_less);
    for (const auto& advertised : digests) {
        const auto hash = parse_digest(advertised.sha256);
        if (!keys.insert(advertised.key).second)
            surface_detail::reject_surface(refusal(reason::identity_duplicate)
                                               .layer_id(row.id)
                                               .foliage_chunk_x(advertised.key.x)
                                               .foliage_chunk_z(advertised.key.z)
                                               .field_path("$.foliage")
                                               .subject_kind("advertised foliage chunk"));
        row.chunks.push_back({advertised.key, hash, row.chunks.size()});
    }
    std::ranges::sort(row.chunks, [](const chunk& left, const chunk& right) { return before(left.key, right.key); });
}

struct pack_key {
    std::string_view layer_id;
    coord region;
};

bool pack_before(const pack_key& left, const pack_key& right) {
    if (left.layer_id == right.layer_id)
        return before(left.region, right.region);
    return ordinal_compare(left.layer_id, right.layer_id) < 0;
}

pack_key key_of(const pack& value) { return {value.layer_id, value.region}; }

refusal pack_error(reason code, const pack& row, std::string_view path) {
    return refusal(code).layer_id(row.layer_id).tile_x(row.region.x).tile_z(row.region.z).field_path(path);
}

void check_pack(const pack& row) {
    (void)parse_digest(row.sha256);
    if (row.layer_id.empty())
        surface_detail::reject_surface(pack_error(reason::schema_value_required, row, "LayerId"));
    if (row.chunk_count < 1 || row.chunk_count > max_chunks) {
        auto detail = refusal(row.chunk_count < 1 ? reason::value_outside_range : reason::work_capacity_exceeded)
                          .field_path("Count")
                          .actual_count(row.chunk_count)
                          .actual_integer(row.chunk_count)
                          .minimum_integer(1)
                          .maximum_integer(max_chunks);
        if (row.chunk_count > max_chunks)
            detail.budget("foliage pack chunks").limit(max_chunks);
        surface_detail::reject_surface(detail);
    }
    const auto expected = pack_header_bytes + row.chunk_count * pack_record_bytes;
    if (expected != row.byte_length)
        surface_detail::reject_surface(pack_error(reason::schema_array_length_mismatch, row, "ByteLength")
                                           .actual_byte_count(row.byte_length)
                                           .expected_byte_count(expected));
}

struct pack_group {
    const pack* reference;
    std::vector<std::pair<coord, std::int32_t>> offsets;
};
using pack_groups = std::map<pack_key, pack_group, decltype(&pack_before)>;

void link_chunk(const layer& row, const chunk& advertised, pack_groups& packs) {
    const auto& stored = row.stored_chunks[advertised.index];
    (void)parse_digest(stored.pack_sha256);
    const auto found = packs.find({row.id, stored.owner_region});
    const auto error = [&](reason code, std::string_view path) {
        return refusal(code)
            .layer_id(row.id)
            .foliage_chunk_x(advertised.key.x)
            .foliage_chunk_z(advertised.key.z)
            .field_path(path);
    };
    if (stored.regions.empty())
        surface_detail::reject_surface(error(reason::value_outside_range, "Regions")
                                           .actual_count(0)
                                           .minimum_integer(1)
                                           .maximum_integer(max_regions));
    if (found == packs.end())
        surface_detail::reject_surface(error(reason::reference_missing, "OwnerRegion")
                                           .tile_x(stored.owner_region.x)
                                           .tile_z(stored.owner_region.z)
                                           .subject_kind("foliage pack"));
    auto& group = found->second;
    if (group.reference->sha256 != stored.pack_sha256)
        surface_detail::reject_surface(error(reason::digest_mismatch, "PackSha256")
                                           .tile_x(stored.owner_region.x)
                                           .tile_z(stored.owner_region.z)
                                           .expected_hash(group.reference->sha256)
                                           .actual_hash(stored.pack_sha256));
    group.offsets.emplace_back(advertised.key, stored.data_offset);
}

void check_pack_group(const pack_group& group) {
    const auto& row = *group.reference;
    if (group.offsets.size() != static_cast<std::size_t>(row.chunk_count))
        surface_detail::reject_surface(pack_error(reason::schema_array_length_mismatch, row, "ChunkCount")
                                           .actual_count(static_cast<std::int64_t>(group.offsets.size()))
                                           .expected_count(row.chunk_count));
    for (std::int32_t index = 0; index < row.chunk_count; ++index) {
        const auto [key, offset] = group.offsets[static_cast<std::size_t>(index)];
        const auto expected = pack_density_offset + index * pack_record_bytes;
        if (offset != expected)
            surface_detail::reject_surface(refusal(reason::foliage_pack_offset_mismatch)
                                               .layer_id(row.layer_id)
                                               .foliage_chunk_x(key.x)
                                               .foliage_chunk_z(key.z)
                                               .index(index)
                                               .field_path("DataOffset")
                                               .actual_integer(offset)
                                               .minimum_integer(expected)
                                               .maximum_integer(expected));
    }
}

void check_storage(block& result) {
    std::vector<const layer*> sorted;
    sorted.reserve(result.layers.size());
    std::set<std::string_view, std::less<>> ids;
    for (const auto& row : result.layers) {
        sorted.push_back(&row);
        ids.insert(row.id);
    }
    for (const auto& row : result.packs)
        if (!ids.contains(row.layer_id))
            surface_detail::reject_surface(
                pack_error(reason::reference_missing, row, "layerId").subject_kind("foliage layer"));
    std::ranges::sort(result.packs, [](const pack& left, const pack& right) {
        if (left.layer_id == right.layer_id && left.region == right.region)
            return left.index < right.index;
        return pack_before(key_of(left), key_of(right));
    });
    pack_groups groups(&pack_before);
    for (const auto& row : result.packs) {
        check_pack(row);
        if (!groups.try_emplace(key_of(row), pack_group{&row, {}}).second)
            surface_detail::reject_surface(
                pack_error(reason::identity_duplicate, row, "Packs").subject_kind("foliage region pack"));
    }

    std::ranges::sort(sorted,
                      [](const layer* left, const layer* right) { return ordinal_compare(left->id, right->id) < 0; });
    for (const auto* row : sorted)
        for (const auto& advertised : row->chunks)
            link_chunk(*row, advertised, groups);
    for (const auto& [key, group] : groups)
        check_pack_group(group);
}

} // namespace

void read_stored(const json_value& layers, const json_value& packs, std::span<const layer_counts> counts, block& result,
                 const values& read) {
    const auto pack_count = count_array(packs, "packs", max_document_chunks, stored_at);
    result.packs = read_rows(packs, pack_count,
                             [&](const json_value& value, std::size_t index) { return read_pack(value, read, index); });
    layers.for_each_element([&](std::size_t index, const json_value& value) {
        const layer_object fields(value, location{}.item("layers", index));
        read_advertised(result.layers[index], fields[layer_field::chunks], counts[index].chunks, read);
    });
    validate_stored_layers(result);
    check_storage(result);
}

} // namespace khaoz::worlddata::map::foliage
