#pragma once

#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/patch_storage.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <functional>
#include <list>
#include <memory>
#include <memory_resource>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_space_tests {

[[nodiscard]] inline std::string numbered(std::string_view stem, std::size_t number) {
    auto digits = std::to_string(number);
    return std::string(stem) + std::string(4 - digits.size(), '0') + digits;
}

/// A fixture whose floor patch carries more records, or other ones.
struct grown_scene {
    using change = std::function<void(std::pmr::vector<map::topology_record>&, grown_scene&)>;

    grown_scene(int seed, const change& grow) : fixture(seed), view(fixture.view) {
        reads.assign(view.reads.begin(), view.reads.end());
        const auto floor =
            std::ranges::find(reads, std::string_view{"floor"}, [](const auto& read) { return read.key.surface_id; });
        REQUIRE(floor != reads.end());
        const auto& data = floor->payload->data();
        anchor = data.key;
        auto storage = std::make_unique<map::patch_storage>(*std::pmr::get_default_resource(), std::size_t{1} << 18U);
        storage->view = data;
        storage->records.assign(data.records.begin(), data.records.end());
        grow(storage->records, *this);
        patch.emplace(map::patch_storage::finish(std::move(storage)));
        floor->payload = &*patch;
        for (const auto& read : reads)
            for (const auto& record : read.payload->data().records)
                records.push_back({{record.id, read.key}, {}});
        std::ranges::sort(records, [](const auto& a, const auto& b) {
            return map::compare_record_ref(a.reference, b.reference) < 0;
        });
        view.reads = reads;
        view.records = records;
        view.scope.minimum = {-1e6F, -1e6F};
        view.scope.maximum = {1e6F, 1e6F};
    }
    grown_scene(const grown_scene&) = delete;

    [[nodiscard]] map::record_ref at(std::string_view id) const { return {id, anchor}; }
    std::string_view name(std::string text) { return names.emplace_back(std::move(text)); }
    static map::topology_record& find(std::pmr::vector<map::topology_record>& in, std::string_view id) {
        const auto found = std::ranges::find(in, id, &map::topology_record::id);
        REQUIRE(found != in.end());
        return *found;
    }
    [[nodiscard]] map::exact_point centre() const {
        map::exact_value height;
        REQUIRE(map::exact_value::make(3, 2, height) == map::exact_status::ok);
        return {fixture.centres[0].x, height, fixture.centres[0].z};
    }

    map_space_tests::prepared_fixture fixture;
    map::map_effective_view view;
    map::patch_key_view anchor{};
    std::list<std::string> names;
    std::list<std::vector<std::string_view>> tags;
    std::list<std::vector<map::record_ref>> references;
    std::vector<map::space_patch_read> reads;
    std::vector<map::space_record_read> records;
    std::optional<map::surface_patch> patch;
};

} // namespace map_space_tests
