#include "scene_plant_area.hpp"

#include "asset_manifest.hpp"
#include "plant_chunk_axis.hpp"
#include "plant_retention.hpp"
#include "scene_plant_input.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

class area_budget final : public plant_retention {
  public:
    area_budget(const foliage::layer& layer, const scene_plant_limits& limits) noexcept
        : layer_(layer), limits_(limits) {}

    [[nodiscard]] bool begin() noexcept override {
        chunk_samples_ = 0;
        return take(256);
    }

    [[nodiscard]] bool sample(std::optional<std::string_view> support, const asset_descriptor& model) override {
        if (chunk_samples_ >= limits_.chunk.samples || all_samples_ >= limits_.chunk.query_samples)
            return false;
        auto bytes = layer_.id.size() + layer_.sampling.id.size() + model.id.size() + support.value_or("").size();
        for (const auto& material : model.material_resource_ids)
            bytes += material.size();
        const auto charge = 512 + 8 * model.material_resource_ids.size() + 2 * bytes;
        if (!take(static_cast<std::int64_t>(charge)))
            return false;
        ++chunk_samples_;
        ++all_samples_;
        return true;
    }

    [[nodiscard]] bool finish(std::size_t) noexcept override { return true; }
    [[nodiscard]] std::int64_t bytes() const noexcept { return bytes_; }

  private:
    [[nodiscard]] bool take(std::int64_t bytes) noexcept {
        if (bytes > limits_.bytes - bytes_)
            return false;
        bytes_ += bytes;
        return true;
    }

    const foliage::layer& layer_;
    const scene_plant_limits& limits_;
    std::int64_t bytes_{};
    std::int64_t chunk_samples_{};
    std::int64_t all_samples_{};
};

std::optional<std::vector<std::int32_t>> chunks_on_axis(const plant_chunk_axis& axis, std::int32_t first,
                                                        std::int32_t last, std::int32_t maximum) {
    std::vector<std::int32_t> chunks;
    for (auto index = first; index <= last;) {
        if (std::cmp_greater_equal(chunks.size(), maximum))
            return std::nullopt;
        chunks.push_back(index);
        if (index == last)
            break;
        index = axis.owner(axis.edge(static_cast<std::int64_t>(index) + 1));
    }
    return chunks;
}

void accumulate(plant_work& total, const plant_work& work) noexcept {
    total.candidates += work.candidates;
    total.samples += work.samples;
    total.prepare_scopes += work.prepare_scopes;
    total.faces += work.faces;
    total.rule_candidates += work.rule_candidates;
    total.mask_candidates += work.mask_candidates;
    total.surface_queries += work.surface_queries;
    total.retained_bytes += work.retained_bytes;
}

} // namespace

scene_plant_area query_scene_plants(const scene_foliage_kernel& kernel, std::string_view layer, plant_rect area,
                                    scene_plant_limits limits) noexcept {
    plant_work work;
    plant_clearance_work clearance_work(limits.clearance_limit);
    const auto failed = [&](plant_failure failure) {
        return scene_plant_area{failure.status, failure.refusal,           {},
                                work,           clearance_work.capacity(), clearance_work.used()};
    };
    try {
        const auto* captured = kernel.captured_layer(layer);
        if (captured == nullptr || !valid_scene_plant_limits(limits))
            return failed(plant_status::invalid);
        if (!std::isfinite(area.min_x) || !std::isfinite(area.max_x) || !std::isfinite(area.min_z) ||
            !std::isfinite(area.max_z) || area.min_x > area.max_x || area.min_z > area.max_z)
            return failed(plant_status::invalid);
        if (area.min_x == area.max_x || area.min_z == area.max_z)
            return {};
        const fp::FpScope scope;
        const plant_chunk_axis x_axis(*captured->description, plant_axis::x),
            z_axis(*captured->description, plant_axis::z);
        constexpr auto down = -std::numeric_limits<float>::infinity();
        const auto x0 = x_axis.owner(area.min_x), z0 = z_axis.owner(area.min_z);
        const auto x1 = x_axis.owner(std::nextafter(area.max_x, down)),
                   z1 = z_axis.owner(std::nextafter(area.max_z, down));
        const auto xs = chunks_on_axis(x_axis, x0, x1, limits.query_chunks);
        if (!xs)
            return failed(plant_status::capacity_exceeded);
        const auto zs = chunks_on_axis(z_axis, z0, z1, limits.query_chunks);
        if (!zs || xs->size() * zs->size() > static_cast<std::size_t>(limits.query_chunks))
            return failed(plant_status::capacity_exceeded);

        area_budget budget(*captured->description, limits);
        scene_plant_area answer;
        for (const auto z : *zs)
            for (const auto x : *xs) {
                const foliage::coord key{x, z};
                const auto before = budget.bytes();
                plant_work chunk_work;
                auto batch = scan_scene_plant_chunk(scope, kernel, *captured->description,
                                                    {key, limits.chunk, area, limits.admission}, budget, chunk_work,
                                                    clearance_work);
                batch.work.retained_bytes = budget.bytes() - before;
                accumulate(work, batch.work);
                if (batch.status != plant_status::complete)
                    return failed({batch.status, batch.refusal});
                answer.chunks.push_back({key, std::move(batch)});
            }
        answer.work = work;
        answer.clearance_units = clearance_work.used();
        return answer;
    } catch (const not_exact&) {
        return failed(plant_status::not_representable);
    } catch (const std::bad_alloc&) {
        return failed(plant_allocation_failure());
    } catch (const std::length_error&) {
        return failed(plant_status::capacity_exceeded);
    }
}

} // namespace khaoz::worlddata::map
