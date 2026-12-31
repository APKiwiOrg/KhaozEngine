#pragma once

#include "khaoz/khaoz_producers.h"
#include "prepared_window_fixture.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::test {

struct window_plant_bindings {
    std::array<std::uint32_t, 1> single{0};
    std::array<std::uint32_t, 3> multipart{1, 2, 3};
    std::array<khaoz_producers_foliage_mesh, 4> meshes{{
        {4, 7, 1, {-1.0F, 0.0F, -1.0F}, {1.0F, 3.0F, 1.0F}, 0.4F, KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT},
        {3, 6, 1, {-0.5F, 1.0F, -0.5F}, {0.5F, 2.0F, 0.5F}, 0.3F, KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT},
        {2, 5, 1, {-0.75F, 0.5F, -0.75F}, {0.75F, 2.5F, 0.75F}, 0.25F, KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT},
        {1, 4, 1, {-1.0F, 1.0F, -1.0F}, {1.0F, 2.0F, 1.0F}, 0.2F, KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT},
    }};
    std::array<khaoz_producers_window_plant_model, 2> models{{
        {single.data(), {1.0F, 0.65F, 1.0F, 0.0F}, 1, 1},
        {multipart.data(), {2.0F, 0.5F, 1.5F, 0.125F}, 3, 0},
    }};

    [[nodiscard]] khaoz_producers_window_plants_desc desc(std::uint32_t chunk) const {
        return {sizeof(khaoz_producers_window_plants_desc),
                khaoz_native_abi_version(),
                chunk,
                8.0F,
                static_cast<std::uint32_t>(models.size()),
                sizeof(models.front()),
                static_cast<std::uint32_t>(meshes.size()),
                sizeof(meshes.front()),
                models.data(),
                meshes.data()};
    }
};

inline worlddata::tiles::world_matrix test_plant_at(worlddata::tiles::vec3 position) noexcept {
    return {{{{1.0F, 0.0F, 0.0F, 0.0F},
              {0.0F, 1.0F, 0.0F, 0.0F},
              {0.0F, 0.0F, 1.0F, 0.0F},
              {position.x, position.y, position.z, 1.0F}}}};
}

inline std::shared_ptr<worlddata::map::window_plant_chunk> make_test_plant_chunk() {
    using worlddata::map::window_plant_chunk;
    const worlddata::map::scene_acquisition_admission ledger({});
    return std::make_shared<window_plant_chunk>(window_plant_chunk{ledger.begin(), {}, {}, {}, {}});
}

class test_plant_window {
  public:
    explicit test_plant_window(std::shared_ptr<worlddata::map::window_plant_chunk> chunk,
                               worlddata::plant_space space = worlddata::plant_space::world,
                               std::array<std::int64_t, 3> anchor = {}) {
        const auto& columns = chunk->columns;
        chunk->view = {columns.transforms, columns.ranks, columns.model_indices, chunk->models, anchor, space};
        using worlddata::map::window_plant_rows;
        const worlddata::map::scene_acquisition_admission ledger({});
        auto rows = std::make_unique<window_plant_rows>(window_plant_rows{ledger.begin()});
        rows->chunks.push_back(std::move(chunk));
        REQUIRE(worlddata::map::publish_window(std::move(rows), token) == KHAOZ_OK);
    }

    test_plant_window(const test_plant_window&) = delete;
    test_plant_window& operator=(const test_plant_window&) = delete;

    ~test_plant_window() { release(); }

    void release() noexcept {
        if (token != 0)
            static_cast<void>(worlddata::map::release_window(token));
        token = 0;
    }

    std::uint64_t token{};
};

struct expanded_window_plants {
    std::vector<khaoz_producers_foliage_instance> instances;
    std::vector<float> roots;
};

inline expanded_window_plants expand_window_plants(const worlddata::plant_chunk_view& plants,
                                                   std::span<const khaoz_producers_window_plant_model> models) {
    expanded_window_plants expanded;
    for (std::size_t row = 0; row < plants.transforms.size(); ++row) {
        const auto& rows = plants.transforms[row].rows;
        const auto& model = models[plants.models[static_cast<std::size_t>(plants.model_indices[row])]];
        khaoz_producers_foliage_instance instance{};
        std::memcpy(instance.transform, &rows, sizeof(instance.transform));
        if (plants.space == worlddata::plant_space::world)
            for (std::size_t axis = 0; axis < plants.anchor.size(); ++axis)
                instance.transform[12 + axis] = static_cast<float>(static_cast<double>(instance.transform[12 + axis]) -
                                                                   static_cast<double>(plants.anchor[axis]));
        std::memcpy(instance.motion, model.motion, sizeof(instance.motion));
        instance.rank = plants.ranks[row];
        instance.casts_shadows = model.casts_shadows;
        for (std::uint32_t part = 0; part < model.part_count; ++part) {
            instance.mesh = model.parts[part];
            expanded.instances.push_back(instance);
            if (plants.space == worlddata::plant_space::world) {
                expanded.roots.push_back(rows[3][0]);
                expanded.roots.push_back(rows[3][2]);
            }
        }
    }
    return expanded;
}

inline khaoz_producers_foliage_desc expanded_plant_desc(const worlddata::plant_chunk_view& plants,
                                                        const expanded_window_plants& expanded,
                                                        const khaoz_producers_window_plants_desc& desc) {
    return {sizeof(khaoz_producers_foliage_desc),
            desc.abi_version,
            static_cast<double>(plants.anchor[0]),
            static_cast<double>(plants.anchor[2]),
            desc.patch_size,
            static_cast<std::uint32_t>(expanded.instances.size()),
            sizeof(khaoz_producers_foliage_instance),
            desc.mesh_count,
            desc.mesh_stride,
            0,
            expanded.instances.data(),
            desc.meshes,
            expanded.roots.empty() ? nullptr : expanded.roots.data()};
}

} // namespace khaoz::test
