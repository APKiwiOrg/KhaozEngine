#pragma once

#include "map_prepared_roof_fixture.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace map_space_tests {

class roof_byte_fixture {
  public:
    roof_byte_fixture(int seed, std::string_view geometry, std::size_t distant)
        : source_(seed, geometry), view_(source_.spaces.view) {
        if (distant == 0)
            return;
        const bool open = geometry == "open-top";
        for (auto surface : view_.surfaces)
            if (!open || surface.ground.id == "floor") {
                surface.indoor.reset();
                surfaces_.push_back(surface);
            }
        patches_.reserve(distant + 1);
        for (auto read : view_.reads) {
            if (read.key.surface_id == "floor") {
                auto floor = storage();
                floor->view = read.payload->data();
                for (auto row : floor->view.records) {
                    if (std::holds_alternative<map::cave_portal>(row.value) ||
                        std::holds_alternative<map::boundary_chain>(row.value) || row.id == "c-outside")
                        continue;
                    if (auto* footprint = std::get_if<map::space_footprint>(&row.value); open && footprint != nullptr)
                        footprint->upper = {map::bound_kind::open_top, {}, {}};
                    floor->records.push_back(row);
                }
                patches_.push_back(map::patch_storage::finish(std::move(floor)));
                read.payload = &patches_.back();
                read.digest = {};
            } else if (open)
                continue;
            reads_.push_back(read);
            for (const auto& record : read.payload->data().records)
                records_.push_back({{record.id, read.key}, {}});
        }
        std::ranges::sort(records_, [](const auto& a, const auto& b) {
            return map::compare_record_ref(a.reference, b.reference) < 0;
        });
        for (std::size_t i = 0; i < distant; ++i) {
            const map::patch_key_view key{open ? "floor" : "other-ceiling", 128 + static_cast<std::int64_t>(i), 128};
            auto patch = storage();
            patch->view = {key, {0, 0, 1, 1}, heights_, cells_, presence_, {}, {}, {}};
            patches_.push_back(map::patch_storage::finish(std::move(patch)));
            reads_.push_back({key, map::surface_patch_status::present, &patches_.back(), {}});
        }
        view_.surfaces = surfaces_;
        view_.reads = reads_;
        view_.records = records_;
    }

    [[nodiscard]] map::roof_scene scene() const {
        return {view_, reads_.empty() ? source_.intent() : map::roof_intent_view{}, {}, true, false};
    }

  private:
    static auto storage() -> std::unique_ptr<map::patch_storage> {
        return std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), 256U);
    }

    prepared_roof_fixture source_;
    map::map_effective_view view_;
    std::vector<map::effective_surface> surfaces_;
    std::vector<map::surface_patch> patches_;
    std::vector<map::space_patch_read> reads_;
    std::vector<map::space_record_read> records_;
    static constexpr std::array<std::int32_t, 4> heights_{};
    static constexpr std::array<map::surface_cell, 1> cells_{{{1, 0, 0, 0, 0, 0}}};
    static constexpr std::array<std::uint64_t, 1> presence_{1};
};

} // namespace map_space_tests
