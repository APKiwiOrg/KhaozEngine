#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_product_fixture.hpp"
#include "tiles_shared_region.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worlddata/tiles/version_facts.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

/// What a patch says of one region. A body makes it an upsert.
struct region_row {
    tiles::region_coord region;
    khaoz_tiles_action action = KHAOZ_TILES_KEEP;
    khaoz_tiles_action source = KHAOZ_TILES_KEEP;
    khaoz_worldstore_change_cause cause = KHAOZ_WORLDSTORE_EDIT;
    std::optional<region_draft> body = {};
    std::string canonical = {};
};

[[nodiscard]] inline region_row resident(region_draft body, std::string canonical = {}) {
    region_row row{body.coord, KHAOZ_TILES_UPSERT};
    row.body = std::move(body);
    row.canonical = std::move(canonical);
    return row;
}

/// A document and its next patch, which a test can break before it sends it. The patch covers all residents.
class patched_world {
  public:
    explicit patched_world(khaoz_tiles_patch_tag tag) {
        desc.byte_size = static_cast<std::uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.tag = static_cast<std::uint8_t>(tag);
        desc.all_residents = desc.has_order_cause = 1;
        desc.order_cause = KHAOZ_WORLDSTORE_EDIT;
        set_header(empty_world().header);
    }

    void set_header(const tiles::manifest& header) {
        header_ = tiles::encode_manifest_rows(header);
        desc.header = bytes(header_);
        desc.header_bytes = static_cast<std::uint32_t>(header_.size());
    }

    /// Selects a catalog. A patch that says nothing about it keeps the last one.
    void set_catalog(const tiles::catalog_data& catalog) {
        catalog_ = tiles::encode_catalog_rows(catalog);
        desc.catalog = bytes(catalog_);
        desc.catalog_bytes = static_cast<std::uint32_t>(catalog_.size());
        desc.catalog_action = KHAOZ_TILES_UPSERT;
        desc.catalog_covered = 1;
    }

    /// Drops the rows and their tokens, and the catalog of the patch.
    void clear() {
        regions.clear();
        shared.clear();
        texts_.clear();
        ordinal_ = 0;
        desc.catalog = nullptr;
        desc.catalog_bytes = 0;
        desc.catalog_action = KHAOZ_TILES_KEEP;
    }

    khaoz_tiles_patch_region& add(const region_row& input) {
        auto& row = regions.emplace_back();
        row.rx = input.region.rx;
        row.rz = input.region.rz;
        row.action = static_cast<std::uint8_t>(input.action);
        row.source_action = static_cast<std::uint8_t>(input.source);
        row.cause = static_cast<std::uint8_t>(input.cause);
        if (input.action == KHAOZ_TILES_UPSERT || input.action == KHAOZ_TILES_RETAIN)
            row.ordinal = ordinal_++;
        if (!input.body)
            return row;
        if (desc.tag == KHAOZ_TILES_SHARED_LIVE) {
            auto& region = shared.emplace_back(store_region(*input.body));
            row.planes = region.planes.data();
            row.plane_count = static_cast<std::uint32_t>(region.planes.size());
            set_rows(row, region.rows);
        } else {
            set_rows(row, texts_.emplace_back(tiles::encode_region_rows(store_region(*input.body))));
        }
        if (!input.canonical.empty()) {
            row.canonical = bytes(texts_.emplace_back(input.canonical));
            row.canonical_bytes = static_cast<std::uint32_t>(input.canonical.size());
        }
        return row;
    }

    static void set_rows(khaoz_tiles_patch_region& row, const std::string& rows) {
        row.rows = bytes(rows);
        row.row_bytes = static_cast<std::uint32_t>(rows.size());
    }

    /// The next patch builds on what this one published.
    khaoz_status send() {
        desc.regions = regions.data();
        desc.region_count = static_cast<std::uint32_t>(regions.size());
        info = {};
        refusal = {};
        const auto status = khaoz_tiles_apply_patch(owner.token, &desc, &info, &refusal);
        if (status == KHAOZ_OK && refusal.present == 0) {
            desc.lineage = info.lineage;
            desc.expected_base = info.generation;
            desc.prior_binding = info.binding;
        }
        return status;
    }

    /// Sends a patch that has to be published.
    std::shared_ptr<const worlddata::version> publish() {
        REQUIRE(send() == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        return current();
    }

    [[nodiscard]] std::shared_ptr<const worlddata::version> current() const {
        RetainedLease lease;
        khaoz_worldstore_lease_info head{};
        REQUIRE(khaoz_worldstore_lease_current(owner.token, &head) == KHAOZ_OK);
        lease.token = head.lease;
        std::shared_ptr<const worlddata::version> snapshot;
        REQUIRE(worlddata::acquire_leased_version(lease.token, snapshot) == KHAOZ_OK);
        return snapshot;
    }

    OwnedWorldDocument owner;
    khaoz_tiles_patch_desc desc{};
    std::vector<khaoz_tiles_patch_region> regions;
    std::deque<shared_region> shared;
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};

  private:
    static const std::uint8_t* bytes(const std::string& text) {
        const void* data = text.data();
        return static_cast<const std::uint8_t*>(data);
    }

    std::string header_, catalog_;
    std::deque<std::string> texts_;
    std::uint32_t ordinal_ = 0;
};

template <class T>
[[nodiscard]] std::optional<bool> same_value(const worlddata::block& lhs, const worlddata::block& rhs) {
    const auto* left = dynamic_cast<const tiles::tile_block<T>*>(&lhs);
    const auto* right = dynamic_cast<const tiles::tile_block<T>*>(&rhs);
    if (!left || !right)
        return std::nullopt;
    if constexpr (std::is_same_v<T, tiles::manifest>) {
        return tiles::encode_manifest_rows(left->value) == tiles::encode_manifest_rows(right->value);
    } else if constexpr (std::is_same_v<T, tiles::admission>) {
        auto other = right->value;
        other.lineage = left->value.lineage;
        return left->value == other;
    } else {
        return left->value == right->value;
    }
}

/// Whether two blocks hold the same, and since the same generation. The lineage of the document does not count.
[[nodiscard]] inline bool same_block(const worlddata::block& lhs, const worlddata::block& rhs) {
    if (lhs.generation() != rhs.generation())
        return false;
    const auto* region = dynamic_cast<const tiles::region_block*>(&lhs);
    const auto* other_region = dynamic_cast<const tiles::region_block*>(&rhs);
    if (region && other_region)
        return tiles::encode_region_rows(*region) == tiles::encode_region_rows(*other_region);
    const auto* catalog = dynamic_cast<const tiles::catalog_block*>(&lhs);
    const auto* other_catalog = dynamic_cast<const tiles::catalog_block*>(&rhs);
    if (catalog && other_catalog)
        return tiles::encode_catalog_rows(*catalog) == tiles::encode_catalog_rows(*other_catalog);
    for (const auto same :
         {same_value<tiles::manifest>(lhs, rhs), same_value<tiles::admission>(lhs, rhs),
          same_value<tiles::source_hash>(lhs, rhs), same_value<tiles::canonical_content>(lhs, rhs),
          same_value<std::vector<tiles::region_coord>>(lhs, rhs), same_value<tiles::stray_objects>(lhs, rhs)})
        if (same)
            return *same;
    throw std::logic_error("Two blocks of one key differ in kind, or the kind is new");
}

/// Two documents after the same step: every block, the newest change of each kind with the removed blocks counted in,
/// and what changed since the step before.
inline void check_same_step(const worlddata::version& lhs, const worlddata::version& rhs,
                            const worlddata::version* lhs_before = nullptr,
                            const worlddata::version* rhs_before = nullptr) {
    CHECK(lhs.generation() == rhs.generation());
    const auto left = lhs.entries(), right = rhs.entries();
    REQUIRE(left.size() == right.size());
    for (std::size_t i = 0; i < left.size(); ++i) {
        CAPTURE(left[i].key.kind);
        CAPTURE(left[i].key.x);
        REQUIRE((left[i].key == right[i].key));
        CHECK(left[i].generation == right[i].generation);
        CHECK(same_block(*left[i].value, *right[i].value));
    }
    for (int kind = tiles::geometry_kind; kind <= tiles::strays_kind; ++kind) {
        CAPTURE(kind);
        const auto any = tiles::tile_key(static_cast<tiles::tile_kind>(kind));
        CHECK(lhs.newest_change(any) == rhs.newest_change(any));
    }
    if (!lhs_before || !rhs_before)
        return;
    const auto same_change = [](const worlddata::change_entry& one, const worlddata::change_entry& other) {
        return one.key == other.key && one.kind == other.kind && one.cause == other.cause &&
               one.generation == other.generation;
    };
    CHECK(std::ranges::equal(worlddata::diff(*lhs_before, lhs), worlddata::diff(*rhs_before, rhs), same_change));
}

} // namespace khaoz::test
