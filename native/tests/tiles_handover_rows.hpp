#pragma once

#include "tiles_product_input.hpp"
#include "tiles_shared_region.hpp"
#include "worlddata/tiles/layer_list.hpp"

#include <algorithm>
#include <bit>
#include <deque>
#include <span>
#include <stdexcept>

namespace khaoz::test {

class handover_rows {
  public:
    handover_rows() = default;
    ~handover_rows() {
        for (const auto token : row_tokens_)
            khaoz_tiles_block_release(token);
    }
    handover_rows(const handover_rows&) = delete;
    handover_rows& operator=(const handover_rows&) = delete;

    void set_header(const tiles::manifest& source) {
        paths_.clear();
        for (const auto& path : tiles::required_row(source.catalog_paths))
            paths_.push_back(text(path));
        header = {text(source.id),
                  text(source.display_name),
                  paths_.data(),
                  source.next_object_id,
                  static_cast<std::uint32_t>(paths_.size()),
                  source.plane_count,
                  source.tile_size,
                  source.plane_height};
        desc.header = &header;
    }

    void set_parts(const product_input& input) {
        set_header(input.header);
        set_foliage(input.header);
        set_clearance(input.header);
        set_index(input.header);
        set_catalog(input.catalog);
    }

    void set_foliage(const tiles::manifest& input) {
        set_view(foliage_, foliage_bytes_, input.foliage_layers ? tiles::encode_manifest_rows(input) : std::string{});
        desc.foliage = &foliage_;
    }

    void set_clearance(const tiles::manifest& input) {
        set_view(clearance_, clearance_bytes_, input.clearance ? tiles::encode_manifest_rows(input) : std::string{});
        desc.clearance = &clearance_;
    }

    void set_index(const tiles::manifest& input) {
        set_view(index_, index_bytes_, tiles::encode_manifest_rows(input));
        desc.index = &index_;
    }

    void set_catalog(const std::optional<tiles::catalog_data>& input) {
        set_view(catalog_, catalog_bytes_, input ? tiles::encode_catalog_rows(*input) : std::string{});
        desc.catalogs = &catalog_;
    }

    khaoz_tiles_region_blocks& add_state(tiles::region_coord coord, khaoz_tiles_region_state state,
                                         khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT) {
        auto& row = regions.emplace_back();
        row.rx = coord.rx;
        row.rz = coord.rz;
        row.state = static_cast<std::uint8_t>(state);
        row.cause = static_cast<std::uint8_t>(cause);
        return row;
    }

    void add_known(const tiles::manifest_region& input, khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT) {
        add_state({input.rx, input.rz}, KHAOZ_TILES_REGION_KNOWN, cause).hash = text(input.hash);
    }

    khaoz_tiles_region_blocks& add_loaded(const region_draft& input, bool arrived = true,
                                          khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT) {
        return add_loaded(store_region(input), arrived, cause);
    }

    khaoz_tiles_region_blocks& add_loaded(const tiles::region_block& input, bool arrived = true,
                                          khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT) {
        auto& row = add_state(input.coord, KHAOZ_TILES_REGION_LOADED, cause);
        row.arrived = static_cast<std::uint8_t>(arrived);
        auto& planes = planes_.emplace_back();
        for (const auto& source : input.planes) {
            auto& plane = planes.emplace_back();
            tiles::each_layer([&](tiles::layer_row place, auto member) {
                if (const auto& values = source.*member) {
                    layers.emplace_back(std::span(values->data(), values->size()));
                    std::span(plane.layers)[static_cast<std::size_t>(std::countr_zero(place.bit))] =
                        layers.back().token;
                }
            });
        }
        row.planes = planes.data();
        row.plane_count = static_cast<std::uint32_t>(planes.size());
        row.objects = pack(input.objects, KHAOZ_TILES_BLOCK_OBJECTS, &khaoz_tiles_object_slot::archetype);
        row.markers = pack(input.markers, KHAOZ_TILES_BLOCK_MARKERS, &khaoz_tiles_marker_slot::name);
        return row;
    }

    [[nodiscard]] khaoz_tiles_handover records(const khaoz_tiles_publication_info& base, std::uint32_t loaded) const {
        auto ready = desc;
        ready.lineage = base.lineage;
        ready.base = base.generation;
        ready.regions = regions.data();
        ready.region_count = static_cast<std::uint32_t>(regions.size());
        ready.loaded_count = loaded;
        return ready;
    }

    khaoz_tiles_handover desc{
        sizeof(desc), khaoz_native_abi_version(), 0, 0, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, 0, 0};
    khaoz_tiles_world_header header{};
    std::vector<khaoz_tiles_region_blocks> regions;
    std::vector<owned_layer> layers;

  private:
    static void set_view(khaoz_tiles_byte_view& view, std::string& bytes, std::string payload) {
        bytes = std::move(payload);
        const void* data = bytes.data();
        view = {sizeof(view), khaoz_native_abi_version(), static_cast<const std::uint8_t*>(data),
                static_cast<std::uint32_t>(bytes.size()), 0};
    }

    khaoz_tiles_text_view text(const tiles::nullable_manifest_text& value) {
        if (!value)
            return {};
        const auto units = tiles::ordinal_key(tiles::text_ref(value));
        if (!units)
            throw tiles::invalid_manifest_row{};
        auto& stored = texts_.emplace_back(units->begin(), units->end());
        return {stored.data(), static_cast<std::uint32_t>(stored.size()), 1, {}};
    }

    template <tiles::row_slot Slot>
    khaoz_worldstore_token pack(const tiles::row_list<Slot>& rows, khaoz_tiles_block_kind kind,
                                khaoz_tiles_text_place Slot::* text_member) {
        if (rows.empty())
            return 0;
        std::uint32_t units = 0;
        for (const auto& row : rows)
            for (const auto place : {row.*text_member, row.tags})
                if (place.length != KHAOZ_TILES_NO_TEXT)
                    units = std::max(units, place.offset + place.length);
        const void* texts = rows.end();
        auto& token = row_tokens_.emplace_back();
        void* data = nullptr;
        if (khaoz_tiles_block_create(kind, static_cast<std::uint32_t>(rows.size()), rows.begin(),
                                     units ? static_cast<const std::uint16_t*>(texts) : nullptr, units, &token,
                                     &data) != KHAOZ_OK)
            throw std::runtime_error("No block of rows");
        return token;
    }

    std::deque<std::vector<std::uint16_t>> texts_;
    std::vector<khaoz_tiles_text_view> paths_;
    std::deque<std::vector<khaoz_tiles_plane_blocks>> planes_;
    std::vector<khaoz_worldstore_token> row_tokens_;
    khaoz_tiles_byte_view foliage_{}, clearance_{}, index_{}, catalog_{};
    std::string foliage_bytes_, clearance_bytes_, index_bytes_, catalog_bytes_;
};

} // namespace khaoz::test
