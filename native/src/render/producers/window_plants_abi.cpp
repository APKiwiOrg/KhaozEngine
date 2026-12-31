#include "abi/abi_guard.hpp"
#include "abi/abi_version.hpp"
#include "abi/last_error.hpp"
#include "common/fp_scope.hpp"
#include "foliage_layout_kernel.hpp"
#include "khaoz/khaoz_producers.h"
#include "khaoz/worlddata/prepared_window.hpp"
#include "producer_results.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render::producers;
namespace worlddata = khaoz::worlddata;

struct plant_part {
    std::uint32_t row;
    std::uint32_t part;

    auto operator<=>(const plant_part&) const = default;
};

struct plant_source {
    const worlddata::plant_chunk_view& plants;
    std::span<const khaoz_producers_window_plant_model> models;
    std::span<const khaoz_producers_foliage_mesh> meshes;
    float patch_size;

    [[nodiscard]] const khaoz_producers_window_plant_model* model_at(std::uint32_t row) const noexcept {
        const auto local = static_cast<std::uint32_t>(plants.model_indices[row]);
        if (local >= plants.models.size() || plants.models[local] >= models.size())
            return nullptr;
        const auto& model = models[plants.models[local]];
        return model.part_count == 0 ? nullptr : &model;
    }

    [[nodiscard]] std::uint64_t expansion_capacity() const noexcept {
        std::uint64_t count = 0;
        for (std::uint32_t row = 0; row < plants.transforms.size(); ++row) {
            const auto* model = model_at(row);
            if (!model)
                break;
            count += model->part_count;
        }
        return count;
    }

    [[nodiscard]] khaoz_producers_foliage_instance instance(plant_part at) const noexcept {
        const auto& model = models[plants.models[static_cast<std::uint32_t>(plants.model_indices[at.row])]];
        const auto& matrix = plants.transforms[at.row].rows;
        khaoz_producers_foliage_instance instance;
        static_assert(sizeof(instance.transform) == sizeof(matrix));
        std::memcpy(instance.transform, &matrix, sizeof(instance.transform));
        if (plants.space == worlddata::plant_space::world)
            for (std::size_t axis = 0; axis < plants.anchor.size(); ++axis)
                instance.transform[12 + axis] =
                    static_cast<float>(static_cast<double>(matrix[3][axis]) - static_cast<double>(plants.anchor[axis]));
        std::memcpy(instance.motion, model.motion, sizeof(instance.motion));
        instance.rank = plants.ranks[at.row];
        instance.mesh = model.parts[at.part];
        instance.casts_shadows = model.casts_shadows;
        instance.reserved0 = 0;
        return instance;
    }

    [[nodiscard]] std::array<double, 2> root(plant_part at,
                                             const khaoz_producers_foliage_instance& row) const noexcept {
        if (plants.space == worlddata::plant_space::world) {
            const auto& translation = plants.transforms[at.row].rows[3];
            return {translation[0], translation[2]};
        }
        return {static_cast<double>(plants.anchor[0]) + row.transform[12],
                static_cast<double>(plants.anchor[2]) + row.transform[14]};
    }

    template <class Visit> foliage_kernel::refusal<plant_part> walk(Visit visit) const {
        for (std::uint32_t row = 0; row < plants.transforms.size(); ++row) {
            const auto* model = model_at(row);
            if (!model)
                return {KHAOZ_PRODUCERS_FOLIAGE_REASON_MODEL_MISSING, {row, std::numeric_limits<std::uint32_t>::max()}};
            for (std::uint32_t part = 0; part < model->part_count; ++part) {
                if (model->parts[part] >= meshes.size())
                    return {KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_INDEX, {row, part}};
                if (meshes[model->parts[part]].state == KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT)
                    return {KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_ABSENT, {row, part}};
                if (const auto reason = visit({row, part}); reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE)
                    return {reason, {row, part}};
            }
        }
        return {};
    }
};

struct plant_rows final : producer_result {
    std::unique_ptr<khaoz_producers_foliage_packed[]> packed;
    std::vector<khaoz_producers_foliage_patch> patches;
};

bool valid_desc(const khaoz_producers_window_plants_desc& desc) noexcept {
    if (desc.model_stride != sizeof(khaoz_producers_window_plant_model) ||
        desc.mesh_stride != sizeof(khaoz_producers_foliage_mesh) || !std::isfinite(desc.patch_size) ||
        !(desc.patch_size > 0.0F) || (desc.model_count != 0 && !desc.models) || (desc.mesh_count != 0 && !desc.meshes))
        return false;
    const std::span models(desc.models, desc.model_count);
    const std::span meshes(desc.meshes, desc.mesh_count);
    return std::ranges::all_of(
               models,
               [](const auto& model) { return model.casts_shadows <= 1 && (model.part_count == 0 || model.parts); }) &&
           std::ranges::all_of(meshes,
                               [](const auto& mesh) { return mesh.state <= KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE; });
}

khaoz_status build(const khaoz::fp::FpScope& scope, const plant_source& source,
                   khaoz_producers_window_plants_result& result) {
    constexpr auto most_rows = std::numeric_limits<std::uint32_t>::max();
    if (source.plants.transforms.size() > most_rows)
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    const auto capacity = source.expansion_capacity();
    if (capacity > most_rows) {
        khaoz::abi::set_last_error("Window plants: the chunk has too many parts");
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    }

    const auto rows = std::make_shared<plant_rows>();
    std::vector<plant_part> order;
    if (const auto refused = foliage_kernel::lay_out_foliage(scope, source, static_cast<std::uint32_t>(capacity), order,
                                                             rows->patches, true);
        refused.reason != KHAOZ_PRODUCERS_FOLIAGE_REASON_NONE) {
        result.refusal = {refused.reason, refused.input.row, refused.input.part};
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    if (!order.empty()) {
        rows->packed = std::make_unique_for_overwrite<khaoz_producers_foliage_packed[]>(order.size());
        foliage_kernel::pack_foliage(scope, source, std::span<const plant_part>(order), rows->packed.get());
    }

    khaoz_producers_window_plants_result made{};
    made.packed = rows->packed.get();
    made.patches = rows_of<khaoz_producers_foliage_patch>(rows->patches);
    made.instance_count = static_cast<std::uint32_t>(order.size());
    made.patch_count = static_cast<std::uint32_t>(rows->patches.size());
    std::ranges::copy(source.plants.anchor, made.anchor);
    if (const auto status = keep_result(rows, made.token); status != KHAOZ_OK)
        return status;
    result = made;
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_producers_window_plants(std::uint64_t window,
                                                      const khaoz_producers_window_plants_desc* desc,
                                                      khaoz_producers_window_plants_result* result) {
    if (!desc || !result || desc->byte_size != sizeof(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc->abi_version != khaoz::current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;

    return khaoz::abi::guard([&]() -> khaoz_status {
        std::optional<worlddata::prepared_plant_chunk> share;
        if (const auto status = worlddata::share_plant_chunk(window, desc->chunk, share); status != KHAOZ_OK)
            return status;

        const khaoz::fp::FpScope scope;
        const auto settings = *desc;
        if (!valid_desc(settings))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const plant_source source{share->view(),
                                  {settings.models, settings.model_count},
                                  {settings.meshes, settings.mesh_count},
                                  settings.patch_size};
        return build(scope, source, *result);
    });
}
