#include "foliage_pack_source.hpp"

#include "foliage_pack_file.hpp"
#include "map_text.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"

#include <filesystem>
#include <map>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map::foliage {
namespace {

using reason = refusal_reason;
using pack_file_cell = content_cell<density_pack>;
using pack_file_answer = std::variant<pack_file_cell::content, density_read>;

struct checked_pack {
    pack_file_cell::content bytes;
};

using pack_cell = content_cell<checked_pack>;
using stored_pack_answer = std::variant<pack_cell::content, density_read>;

struct region_key {
    std::string_view layer_id;
    coord region;
};

struct region_before {
    bool operator()(const region_key& left, const region_key& right) const noexcept {
        const auto order = ordinal_compare(left.layer_id, right.layer_id);
        return order == 0 ? before(left.region, right.region) : order < 0;
    }
};

struct pack_slot {
    pack_slot(const pack& name, std::shared_ptr<pack_file_cell> file) : reference(name), wire(std::move(file)) {}

    const pack& reference;
    std::shared_ptr<pack_file_cell> wire;
    std::vector<const chunk*> rows;
    pack_cell payload;
};

constexpr std::int32_t row_from_offset(std::int32_t offset) noexcept {
    return (offset - static_cast<std::int32_t>(pack_data_offset(0))) / static_cast<std::int32_t>(pack_row_bytes);
}

std::filesystem::path pack_path(std::string_view folder, const pack& reference) {
    auto root = std::filesystem::path(std::u8string(folder.begin(), folder.end()));
    std::string region("r_");
    region.append(std::to_string(reference.region.x)).push_back('_');
    region.append(std::to_string(reference.region.z));
    return root / "tiles" / "foliage" / region / (std::string(reference.sha256) + ".pack");
}

density_read storage_error(surface_storage_failure failed) {
    if (failed.status == surface_patch_status::missing)
        return {density_read_status::unavailable, {}, {}, std::move(failed.detail)};
    if (failed.detail && failed.detail->reason == reason::out_of_memory)
        return {density_read_status::out_of_memory, {}, {}, std::move(failed.detail)};
    if (failed.detail && failed.detail->reason == reason::work_capacity_exceeded)
        return {density_read_status::capacity_exceeded, {}, {}, std::move(failed.detail)};
    return {density_read_status::invalid, {}, {}, std::move(failed.detail)};
}

refusal pack_error(reason code, const pack& reference) noexcept {
    return refusal(code).layer_id(reference.layer_id).tile_x(reference.region.x).tile_z(reference.region.z);
}

pack_file_answer read_pack_file(std::string_view folder, const pack& reference, std::uint64_t& reads) {
    ++reads;
    auto read = read_foliage_pack_snapshot(pack_path(folder, reference),
                                           static_cast<std::size_t>(reference.byte_length), pack_max_bytes);
    if (auto* failed = std::get_if<surface_storage_failure>(&read))
        return storage_error(std::move(*failed));
    auto* bytes = std::get_if<std::vector<std::byte>>(&read);
    if (!bytes)
        return density_read{density_read_status::invalid};
    const auto digest = hex_text(sha256(*bytes));
    if (digest != reference.sha256)
        return density_read{density_read_status::invalid,
                            {},
                            {},
                            pack_error(reason::digest_mismatch, reference)
                                .expected_hash(reference.sha256)
                                .actual_hash(std::string_view(digest))
                                .digest_kind("foliage pack")};
    auto decoded = density_pack::decode(std::move(*bytes));
    if (auto* failed = std::get_if<refusal>(&decoded))
        return density_read{failed->reason == reason::out_of_memory ? density_read_status::out_of_memory
                                                                    : density_read_status::invalid,
                            {},
                            {},
                            std::move(*failed)};
    if (auto* available = std::get_if<pack_file_cell::content>(&decoded))
        return std::move(*available);
    return density_read{density_read_status::invalid};
}

stored_pack_answer load(std::string_view folder, const pack_slot& slot, std::uint64_t& reads) {
    const auto& reference = slot.reference;
    auto wire = slot.wire->get([&] { return read_pack_file(folder, reference, reads); });
    if (auto* failed = std::get_if<density_read>(&wire))
        return std::move(*failed);
    auto* bytes = std::get_if<pack_file_cell::content>(&wire);
    if (!bytes)
        return density_read{density_read_status::invalid};
    auto& available = *bytes;
    const auto byte_count =
        std::int64_t{pack_header_bytes} + std::int64_t{pack_row_bytes} * static_cast<std::int64_t>(available->size());
    if (byte_count != reference.byte_length)
        return density_read{density_read_status::invalid,
                            {},
                            {},
                            pack_error(reason::schema_array_length_mismatch, reference)
                                .field_path("ByteLength")
                                .actual_byte_count(byte_count)
                                .expected_byte_count(reference.byte_length)};
    if (available->size() != slot.rows.size())
        return density_read{density_read_status::invalid,
                            {},
                            {},
                            pack_error(reason::schema_array_length_mismatch, reference)
                                .field_path("ChunkCount")
                                .actual_count(static_cast<std::int64_t>(available->size()))
                                .expected_count(static_cast<std::int64_t>(slot.rows.size()))};
    for (std::size_t index = 0; index < slot.rows.size(); ++index) {
        const auto row = available->at(index);
        if (!row)
            return density_read{density_read_status::invalid};
        const auto& expected = *slot.rows[index];
        const auto error = [&](reason code) {
            return pack_error(code, reference)
                .foliage_chunk_x(expected.key.x)
                .foliage_chunk_z(expected.key.z)
                .index(static_cast<std::int32_t>(index));
        };
        if (row->key != expected.key)
            return density_read{
                density_read_status::invalid, {}, {}, error(reason::authored_value_mismatch).field_path("Key")};
        if (row->sha256 != expected.sha256) {
            const auto expected_hash = hex_text(expected.sha256);
            const auto actual_hash = hex_text(row->sha256);
            return density_read{density_read_status::invalid,
                                {},
                                {},
                                error(reason::digest_mismatch)
                                    .expected_hash(std::string_view(expected_hash))
                                    .actual_hash(std::string_view(actual_hash))
                                    .digest_kind("foliage density")};
        }
    }
    return std::make_shared<const checked_pack>(checked_pack{std::move(available)});
}

} // namespace

struct foliage_pack_source::storage {
    explicit storage(std::shared_ptr<const map_lease> source) : lease(std::move(source)) {
        const auto* root = lease->picture().root->foliage();
        if (!root)
            return;
        using file_key = std::tuple<std::int32_t, std::int32_t, std::string_view>;
        std::map<file_key, std::shared_ptr<pack_file_cell>> wire_files;
        for (const auto& reference : root->packs) {
            const auto [file, fresh] =
                wire_files.try_emplace(file_key{reference.region.z, reference.region.x, reference.sha256});
            if (fresh)
                file->second = std::make_shared<pack_file_cell>();
            packs.try_emplace(region_key{reference.layer_id, reference.region},
                              std::make_unique<pack_slot>(reference, file->second));
        }
        for (const auto& row : root->layers) {
            layers.try_emplace(row.id, &row);
            for (const auto& advertised : row.chunks) {
                if (!root->stored)
                    continue;
                const auto& stored = row.stored_chunks[advertised.index];
                packs.find({row.id, stored.owner_region})->second->rows.push_back(&advertised);
            }
        }
    }

    std::shared_ptr<const map_lease> lease;
    std::map<std::string_view, const layer*, ordinal_less> layers;
    std::map<region_key, std::unique_ptr<pack_slot>, region_before> packs;
};

foliage_pack_source::foliage_pack_source(std::shared_ptr<const map_lease> lease)
    : data_(std::make_unique<storage>(std::move(lease))) {}

foliage_pack_source::~foliage_pack_source() = default;

foliage_pack_source_result foliage_pack_source::open(std::shared_ptr<const map_lease> lease) noexcept {
    try {
        if (!lease)
            return refusal(reason::prefab_state_unreadable);
        return std::shared_ptr<const foliage_pack_source>(new foliage_pack_source(std::move(lease)));
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

const layer* foliage_pack_source::find_layer(std::string_view id) const noexcept {
    const auto found = data_->layers.find(id);
    return found == data_->layers.end() ? nullptr : found->second;
}

std::optional<density_location> foliage_pack_source::lookup(std::string_view id, coord key) const noexcept {
    const auto* raster = find_layer(id);
    if (!raster)
        return {};
    const auto row = std::ranges::lower_bound(raster->chunks, key, before, &chunk::key);
    if (row == raster->chunks.end() || row->key != key)
        return {};
    const pack* stored = nullptr;
    if (row->index < raster->stored_chunks.size()) {
        const auto& descriptor = raster->stored_chunks[row->index];
        stored = &data_->packs.find({id, descriptor.owner_region})->second->reference;
    }
    return density_location{raster, &*row, stored};
}

density_read foliage_pack_source::read(std::string_view id, coord key, std::uint64_t& reads) const noexcept {
    try {
        const auto named = lookup(id, key);
        if (!named)
            return {density_read_status::absent};
        const auto& raster = *named->raster;
        const auto& advertised = *named->declared;
        if (advertised.index < raster.densities.size())
            return {density_read_status::found,
                    density_pack_row{key, advertised.sha256, raster.densities[advertised.index]}, data_->lease};
        if (!named->stored || data_->lease->picture().folder.empty())
            return {density_read_status::unavailable};
        const auto& slot = *data_->packs.find({id, named->stored->region})->second;
        auto loaded = slot.payload.get([&] { return load(data_->lease->picture().folder, slot, reads); });
        if (auto* failed = std::get_if<density_read>(&loaded)) {
            if (failed->detail && failed->detail->reason == reason::out_of_memory)
                failed->status = density_read_status::out_of_memory;
            return std::move(*failed);
        }
        auto* owner = std::get_if<pack_cell::content>(&loaded);
        if (!owner)
            return {density_read_status::invalid};
        const auto index = row_from_offset(raster.stored_chunks[advertised.index].data_offset);
        const auto value = (*owner)->bytes->at(static_cast<std::size_t>(index));
        return {density_read_status::found, value, std::move(*owner)};
    } catch (const std::bad_alloc&) {
        return {density_read_status::out_of_memory, {}, {}, refusal(reason::out_of_memory)};
    } catch (const std::length_error&) {
        return {density_read_status::out_of_memory, {}, {}, refusal(reason::out_of_memory)};
    } catch (const std::system_error&) {
        return {density_read_status::invalid};
    }
}

} // namespace khaoz::worlddata::map::foliage
