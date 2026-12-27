#pragma once

#include "common/fp_scope.hpp"
#include "tiles_product_input.hpp"
#include "tiles_product_publication.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/region_rows.hpp"

#include <algorithm>
#include <cstdint>
#include <string>
#include <vector>

namespace khaoz::test {

/// Publishes inputs through khaoz_tiles_apply_patch and derives each load, unload and removal from the last one.
class legacy_product_document {
  public:
    [[nodiscard]] khaoz_worldstore_token token() const noexcept { return owner_.token; }

    [[nodiscard]] product_publication publish(const product_input& input) {
        std::vector<tiles::region_coord> residents, sources;
        for (const auto& row : tiles::required_row(input.header.regions))
            sources.push_back({tiles::required_row(row).rx, tiles::required_row(row).rz});
        std::vector<std::string> bodies;
        bodies.reserve(input.residents.size());
        std::vector<khaoz_tiles_patch_region> rows;
        struct change {
            khaoz_tiles_action body, source;
        };
        const auto add = [&](tiles::region_coord coord, change actions) {
            auto& row = rows.emplace_back();
            row.rx = coord.rx;
            row.rz = coord.rz;
            row.action = static_cast<std::uint8_t>(actions.body);
            row.source_action = static_cast<std::uint8_t>(actions.source);
        };
        for (const auto& body : input.residents) {
            const auto& encoded = bodies.emplace_back(tiles::encode_region_rows(store_region(body)));
            add(body.coord, {KHAOZ_TILES_UPSERT, holds(sources_, body.coord) ? KHAOZ_TILES_REMOVE : KHAOZ_TILES_KEEP});
            rows.back().rows = bytes(encoded);
            rows.back().row_bytes = static_cast<std::uint32_t>(encoded.size());
            rows.back().ordinal = static_cast<std::uint32_t>(residents.size());
            residents.push_back(body.coord);
        }
        if (input.all_residents) {
            for (const auto coord : residents_)
                if (!holds(residents, coord))
                    add(coord, {KHAOZ_TILES_REMOVE, holds(sources, coord) ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_KEEP});
            for (const auto coord : sources_)
                if (!holds(sources, coord) && !holds(residents, coord))
                    add(coord, {KHAOZ_TILES_KEEP, KHAOZ_TILES_REMOVE});
        }

        khaoz_tiles_patch_desc desc{};
        desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.lineage = last_.lineage;
        desc.expected_base = last_.generation;
        desc.prior_binding = last_.binding;
        desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
        desc.regions = rows.data();
        desc.region_count = static_cast<std::uint32_t>(rows.size());
        desc.all_residents = desc.has_order_cause = input.all_residents ? 1 : 0;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
        const auto header = tiles::encode_manifest_rows(input.header);
        if (input.header_covered) {
            desc.header = bytes(header);
            desc.header_bytes = static_cast<std::uint32_t>(header.size());
        }
        const auto selected = input.catalog ? tiles::encode_catalog_rows(*input.catalog) : std::string{};
        desc.catalog_covered = input.catalog_covered ? 1 : 0;
        if (input.catalog_covered && !input.same_catalog) {
            desc.catalog_action = static_cast<std::uint8_t>(input.catalog ? KHAOZ_TILES_UPSERT : KHAOZ_TILES_REMOVE);
            desc.catalog = input.catalog ? bytes(selected) : nullptr;
            desc.catalog_bytes = static_cast<std::uint32_t>(selected.size());
        }

        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_apply_patch(owner_.token, &desc, &info, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        last_ = info;
        if (!input.all_residents)
            for (const auto coord : residents_)
                if (!holds(residents, coord))
                    residents.push_back(coord);
        residents_ = std::move(residents);
        if (input.header_covered)
            sources_ = std::move(sources);
        return {owner_.token, info};
    }

  private:
    static const std::uint8_t* bytes(const std::string& text) {
        const void* data = text.data();
        return static_cast<const std::uint8_t*>(data);
    }

    static bool holds(const std::vector<tiles::region_coord>& keys, tiles::region_coord coord) {
        return std::ranges::find(keys, coord) != keys.end();
    }

    OwnedWorldDocument owner_;
    khaoz_tiles_publication_info last_{};
    std::vector<tiles::region_coord> residents_, sources_;
};

struct region_change {
    tiles::region_coord region;
    khaoz_tiles_action action;
    std::optional<region_draft> body;
    khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT;
};

/// A live patch of the listed regions that keeps the catalog.
inline worlddata::version_lease patch_regions(worlddata::document& owner, const std::vector<region_change>& changes) {
    const auto bytes_of = [](const std::string& text) {
        const void* bytes = text.data();
        return static_cast<const std::uint8_t*>(bytes);
    };
    const auto base = owner.lease_current();
    const auto& state = *tiles::admission_of(*base);
    std::vector<std::string> bodies;
    bodies.reserve(changes.size());
    std::vector<khaoz_tiles_patch_region> rows;
    std::uint32_t ordinal = 0;
    for (const auto& change : changes) {
        auto& row = rows.emplace_back();
        row.rx = change.region.rx;
        row.rz = change.region.rz;
        row.action = static_cast<std::uint8_t>(change.action);
        row.cause = static_cast<std::uint8_t>(change.cause);
        if (!change.body)
            continue;
        const auto& encoded = bodies.emplace_back(tiles::encode_region_rows(store_region(*change.body)));
        row.rows = bytes_of(encoded);
        row.row_bytes = static_cast<std::uint32_t>(encoded.size());
        row.ordinal = ordinal++;
    }
    khaoz_tiles_patch_desc desc{};
    desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
    desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    desc.lineage = state.lineage;
    desc.expected_base = base->generation();
    desc.prior_binding = state.binding;
    desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
    desc.regions = rows.data();
    desc.region_count = static_cast<std::uint32_t>(rows.size());
    khaoz_tiles_publication_info info{};
    tiles::refusal_detail refusal;
    const fp::FpScope fp_scope;
    REQUIRE(tiles::apply_patch(owner, fp_scope, {state.lineage, desc, info}, refusal) == KHAOZ_OK);
    REQUIRE_FALSE(refusal.admission_reason);
    return owner.lease_current();
}

/// One patch with every region of a document, which a test can break before it sends it.
class region_patch {
  public:
    region_patch() {
        desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
        desc.header = bytes(header_);
        desc.header_bytes = static_cast<std::uint32_t>(header_.size());
        desc.all_residents = desc.has_order_cause = 1;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
    }

    void put(tiles::region_coord region, std::string rows) {
        rows_.push_back(std::make_unique<std::string>(std::move(rows)));
        khaoz_tiles_patch_region row{};
        row.rx = region.rx;
        row.rz = region.rz;
        row.action = KHAOZ_TILES_UPSERT;
        row.rows = bytes(*rows_.back());
        row.row_bytes = static_cast<std::uint32_t>(rows_.back()->size());
        row.ordinal = static_cast<std::uint32_t>(regions_.size());
        regions_.push_back(row);
        desc.regions = regions_.data();
        desc.region_count = static_cast<std::uint32_t>(regions_.size());
    }

    void put(const region_draft& body) { put(body.coord, encode_region_rows(store_region(body))); }

    void clear() {
        regions_.clear();
        rows_.clear();
        desc.region_count = 0;
    }

    /// Answers on the current version of the document, which it keeps in mind when it published one.
    khaoz_status send() {
        khaoz_tiles_publication_info info{};
        refusal = {};
        const auto status = khaoz_tiles_apply_patch(owner.token, &desc, &info, &refusal);
        if (status == KHAOZ_OK && refusal.present == 0) {
            desc.lineage = info.lineage;
            desc.expected_base = info.generation;
            desc.prior_binding = info.binding;
        }
        return status;
    }

    [[nodiscard]] std::shared_ptr<worlddata::document> writer() const {
        std::shared_ptr<worlddata::document> found;
        REQUIRE(worlddata::acquire_document(owner.token, found) == KHAOZ_OK);
        return found;
    }

    [[nodiscard]] std::uint64_t generation() const { return writer()->lease_current()->generation(); }

    OwnedWorldDocument owner;
    khaoz_tiles_patch_desc desc{};
    khaoz_tiles_refusal refusal{};

  private:
    static const std::uint8_t* bytes(const std::string& text) {
        const void* data = text.data();
        return static_cast<const std::uint8_t*>(data);
    }

    std::string header_ = tiles::encode_manifest_rows(empty_world().header);
    std::vector<std::unique_ptr<std::string>> rows_;
    std::vector<khaoz_tiles_patch_region> regions_;
};

} // namespace khaoz::test
