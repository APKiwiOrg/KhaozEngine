#pragma once

#include "prism_coverage_workspace.hpp"
#include "surface_records.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <optional>
#include <tuple>

namespace khaoz::worlddata::map::prism_coverage {

class footprint_cells {
  public:
    struct refined_cell {
        std::size_t first;
        std::size_t last;
        std::size_t kernel_vertices;
        std::size_t kernel_rows;
    };

    explicit footprint_cells(workspace& owner) : admitted_(owner, this, discard) {}
    [[nodiscard]] std::optional<refined_cell> find(const space_footprint& footprint, std::int32_t slot) const {
        if (!cells_)
            return std::nullopt;
        const auto at = cells_->find({&footprint, slot});
        return at == cells_->end() ? std::nullopt : std::optional(at->second);
    }
    void remember(const space_footprint& footprint, std::int32_t slot, refined_cell value) {
        constexpr std::size_t entry_bytes = 128, map_bytes = 64;
        if (!admitted_.try_reserve(entry_bytes + (cells_ ? 0 : map_bytes)))
            return;
        if (!cells_)
            cells_.emplace();
        cells_->emplace(cell_key{&footprint, slot}, value);
    }

  private:
    struct cell_key {
        const space_footprint* footprint;
        std::int32_t slot;
    };
    struct key_less {
        static auto patch(patch_key_view key) { return std::tuple(key.surface_id, key.slot_x, key.slot_z); }
        static auto record(record_ref reference) { return std::tuple(reference.id, patch(reference.anchor)); }
        static auto bound(const bound_ref& reference) {
            using record_key = decltype(record(record_ref{}));
            return std::tuple(reference.kind, reference.surface_id,
                              reference.opening ? std::optional(record(*reference.opening))
                                                : std::optional<record_key>{});
        }
        bool operator()(const cell_key& a, const cell_key& b) const {
            const auto key = [](const cell_key& cell) {
                const auto& value = *cell.footprint;
                return std::tuple(patch(value.lattice), cell.slot, record(value.space), bound(value.lower),
                                  bound(value.upper));
            };
            return key(a) < key(b);
        }
    };
    static void discard(void* owner) noexcept { static_cast<footprint_cells*>(owner)->cells_.reset(); }

    workspace::cache_charge admitted_;
    std::optional<std::map<cell_key, refined_cell, key_less>> cells_;
};

} // namespace khaoz::worlddata::map::prism_coverage
