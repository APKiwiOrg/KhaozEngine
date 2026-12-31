#pragma once

#include "tiles_handover_rows.hpp"
#include "tiles_product_publication.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <span>
#include <utility>

namespace khaoz::test {

inline std::vector<tiles::region_coord>& draft_broken_order(worlddata::document& owner) {
    constexpr auto key = tiles::tile_key(tiles::order_kind);
    constexpr auto cause = worlddata::change_cause::edit;
    using legacy_order = tiles::tile_block<std::vector<tiles::region_coord>>;
    const auto base = owner.lease_newest();
    if (const auto* stored_order = tiles::tile_part<tiles::resident_order>(*base, tiles::order_kind)) {
        const tiles::resident_order_view order(*stored_order);
        std::vector<tiles::region_coord> rows(order.begin(), order.end());
        owner.remove(key, cause);
        auto& drafted = owner.draft<legacy_order>(key, cause).value;
        drafted = std::move(rows);
        return drafted;
    }
    return owner.draft<legacy_order>(key, cause).value;
}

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
        const auto status = khaoz_tiles_prepare_version(token(), &desc, &info_, &prepared, &refusal);
        RetainedLease held;
        held.token = prepared.lease;
        CAPTURE(refusal.reason);
        CAPTURE(refusal.rx);
        CAPTURE(refusal.rz);
        REQUIRE(status == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        std::shared_ptr<const worlddata::version> snapshot;
        REQUIRE(worlddata::acquire_leased_version(held.token, snapshot) == KHAOZ_OK);
        CHECK_FALSE(tiles::check_complete(*snapshot).reason);
        CHECK_FALSE(tiles::first_mismatch(*snapshot));
        CHECK(std::ranges::all_of(tiles::tile_entries(*snapshot, tiles::region_kind), [&](const auto& entry) {
            const auto* body = dynamic_cast<const tiles::region_block*>(entry.value);
            const auto kept = snapshot->candidates(entry.key);
            // A body that a test drafted by hand has every bit, because nobody looked at its objects.
            return body && (kept == tiles::handover_candidates(*body) || kept == ~std::uint32_t{0});
        }));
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
