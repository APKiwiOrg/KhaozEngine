#pragma once

#include "prefab_inventory.hpp"
#include "refusal_error.hpp"
#include "water_block.hpp"

#include <array>
#include <limits>

namespace khaoz::worlddata::map::inventory {

inline constexpr auto count_maximum = std::numeric_limits<std::int64_t>::max();

struct budget_field {
    std::string_view name;
    std::int64_t prefab_expansion_work::* value;
};

inline constexpr std::array budget_fields{
    budget_field{"MaxInstances", &prefab_expansion_work::instances},
    budget_field{"MaxChildren", &prefab_expansion_work::children},
    budget_field{"MaxReferenceEdges", &prefab_expansion_work::reference_edges},
    budget_field{"MaxPatches", &prefab_expansion_work::patches},
    budget_field{"MaxRecords", &prefab_expansion_work::records},
    budget_field{"MaxGeometryElements", &prefab_expansion_work::geometry_elements},
    budget_field{"MaxBindings", &prefab_expansion_work::bindings},
    budget_field{"MaxOverrides", &prefab_expansion_work::overrides},
    budget_field{"MaxTransfers", &prefab_expansion_work::transfers},
    budget_field{"MaxPayloadBytes", &prefab_expansion_work::payload_bytes},
};

[[nodiscard]] refusal overflow(std::string_view operation, std::optional<std::string_view> document_id = {}) noexcept;
[[nodiscard]] std::int64_t count_inventory_faces(const surface_patch& patch, bool legacy) noexcept;
[[nodiscard]] inline std::int64_t length(auto&& range) noexcept { return static_cast<std::int64_t>(range.size()); }

class counter {
  public:
    counter(const prefab_expansion_limits& limits, std::optional<std::string_view> document_id)
        : maximum_(limits.maximum), document_id_(document_id) {
        for (const auto& field : budget_fields)
            if (maximum_.*field.value < 0)
                reject(refusal(refusal_reason::authored_value_mismatch)
                           .operation("Count")
                           .budget(field.name)
                           .actual_count(maximum_.*field.value));
    }

    void check() const;
    void add(std::int64_t& field, std::int64_t amount) const;
    void product(std::int64_t& field, std::int64_t items, std::int64_t copies = 1) const;
    void text(std::string_view value);
    void domain(const water_domain& value, bool checked_product);
    void record(const topology_record& value, bool references);
    void patch(const surface_patch& value, bool legacy, bool references = false);

    bool apply(const prefab_expansion_work& delta);

    template <typename Visit> void cached(std::optional<prefab_expansion_work>& total, Visit&& visit) {
        if (total && apply(*total))
            return;
        const auto before = work;
        visit();
        auto delta = work;
        for (const auto& field : budget_fields)
            delta.*field.value -= before.*field.value;
        total = delta;
    }

    prefab_expansion_work work;

  private:
    const prefab_expansion_work& maximum_;
    std::optional<std::string_view> document_id_;
};

} // namespace khaoz::worlddata::map::inventory
