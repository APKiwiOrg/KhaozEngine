#pragma once

#include "tiles_product_fixture.hpp"
#include "tiles_shared_region.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/layer_list.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <bit>
#include <deque>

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
        set_view(foliage_, foliage_bytes_,
                 input.header.foliage_layers ? tiles::encode_manifest_rows(input.header) : std::string{});
        set_view(clearance_, clearance_bytes_,
                 input.header.clearance ? tiles::encode_manifest_rows(input.header) : std::string{});
        desc.foliage = &foliage_;
        desc.clearance = &clearance_;
        set_index(input.header);
        set_catalog(input.catalog);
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
        const auto packed = store_region(input);
        row.objects = pack(packed.objects, KHAOZ_TILES_BLOCK_OBJECTS, &khaoz_tiles_object_slot::archetype);
        row.markers = pack(packed.markers, KHAOZ_TILES_BLOCK_MARKERS, &khaoz_tiles_marker_slot::name);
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
        sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, 0, 0, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, 0, 0};
    khaoz_tiles_world_header header{};
    std::vector<khaoz_tiles_region_blocks> regions;
    std::vector<owned_layer> layers;

  private:
    static void set_view(khaoz_tiles_byte_view& view, std::string& bytes, std::string payload) {
        bytes = std::move(payload);
        const void* data = bytes.data();
        view = {sizeof(view), KHAOZ_NATIVE_ABI_VERSION, static_cast<const std::uint8_t*>(data),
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
        REQUIRE(khaoz_tiles_block_create(kind, static_cast<std::uint32_t>(rows.size()), rows.begin(),
                                         units ? static_cast<const std::uint16_t*>(texts) : nullptr, units, &token,
                                         &data) == KHAOZ_OK);
        return token;
    }

    std::deque<std::vector<std::uint16_t>> texts_;
    std::vector<khaoz_tiles_text_view> paths_;
    std::deque<std::vector<khaoz_tiles_plane_blocks>> planes_;
    std::vector<khaoz_worldstore_token> row_tokens_;
    khaoz_tiles_byte_view foliage_{}, clearance_{}, index_{}, catalog_{};
    std::string foliage_bytes_, clearance_bytes_, index_bytes_, catalog_bytes_;
};

class handover_document {
  public:
    handover_document() { REQUIRE(worlddata::acquire_document(owner_.token, writer_) == KHAOZ_OK); }

    [[nodiscard]] worlddata::document& writer() const noexcept { return *writer_; }
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return owner_.token; }
    [[nodiscard]] const khaoz_tiles_publication_info& newest() const noexcept { return info_; }

    void publish(const product_publication& prepared) {
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_publish_version(token(), prepared.lease.token, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
    }

    [[nodiscard]] khaoz_tiles_publication_info abandon() {
        REQUIRE(khaoz_tiles_abandon_versions(token(), &info_) == KHAOZ_OK);
        return info_;
    }

    [[nodiscard]] product_publication prepare(const handover_rows& input, std::uint32_t loaded) {
        const auto desc = input.records(info_, loaded);
        khaoz_worldstore_lease_info prepared{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_prepare_version(token(), &desc, &info_, &prepared, &refusal) == KHAOZ_OK);
        RetainedLease held;
        held.token = prepared.lease;
        REQUIRE(refusal.present == 0);
        std::shared_ptr<const worlddata::version> snapshot;
        REQUIRE(worlddata::acquire_leased_version(held.token, snapshot) == KHAOZ_OK);
        CHECK_FALSE(tiles::check_complete(*snapshot).reason);
        CHECK_FALSE(tiles::first_mismatch(*snapshot));
        return {{std::exchange(held.token, 0), prepared.generation}, info_};
    }

    [[nodiscard]] product_publication prepare_world(const product_input& input, bool split = false) {
        handover_rows header;
        header.set_parts(input);
        const auto& known = tiles::required_row(input.header.regions);
        if (!split || input.residents.size() + known.size() < 2) {
            for (const auto& row : known)
                header.add_known(tiles::required_row(row));
            for (const auto& row : input.residents)
                header.add_loaded(row);
            return prepare(header, static_cast<std::uint32_t>(input.residents.size()));
        }
        bool first = true;
        for (std::size_t i = 0; i < known.size(); ++i) {
            handover_rows next;
            auto& rows = first ? header : next;
            rows.add_known(tiles::required_row(known.at(i)));
            if (input.residents.empty() && i + 1 == known.size())
                return prepare(rows, 0);
            static_cast<void>(prepare(rows, 0));
            first = false;
        }
        std::uint32_t loaded = 0;
        const auto residents = std::span(input.residents);
        for (const auto& resident : residents.first(residents.size() - 1)) {
            handover_rows next;
            auto& rows = first ? header : next;
            rows.add_loaded(resident);
            static_cast<void>(prepare(rows, ++loaded));
            first = false;
        }
        handover_rows last;
        auto& rows = first ? header : last;
        rows.add_loaded(residents.back());
        return prepare(rows, loaded + 1);
    }

  private:
    OwnedWorldDocument owner_;
    std::shared_ptr<worlddata::document> writer_;
    khaoz_tiles_publication_info info_{};
};

} // namespace khaoz::test
