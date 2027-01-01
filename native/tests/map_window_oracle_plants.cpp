#include "map_window_oracle_plants.hpp"

#include "worlddata/map/plant_raster.hpp"
#include "worlddata/map/scene_foliage_kernel.hpp"
#include "worlddata/map/scene_plant_chunk.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <optional>
#include <sstream>
#include <string>
#include <utility>
#include <variant>

namespace map_window_oracle {
namespace {

using kernel = std::shared_ptr<const scene_foliage_kernel>;

comparison refused(const scene_foliage_window_failure& failure, std::string_view operation) {
    std::ostringstream text;
    text << operation << " status=" << static_cast<unsigned>(failure.status);
    if (failure.detail) {
        text << " reason=" << static_cast<unsigned>(failure.detail->reason)
             << " operation=" << failure.detail->operation().view() << " field=" << failure.detail->field_path().view()
             << " budget=" << failure.detail->budget().view() << " layer=" << failure.detail->layer_id().view();
    }
    return {failure.status == scene_status::capacity_exceeded ? outcome::narrow_limit : outcome::difference,
            text.str()};
}

kernel whole_kernel(scene_foliage_window plan) {
    const auto limits = whole_limits().demand;
    plan.limits = limits;
    plan.dependency_scope.surfaces.limits = whole_query();
    scene_demand_result demand;
    demand.backing = plan.generation;
    for (const auto& entry : plan.generation->contents().foliage_chunks)
        demand.foliage_selection.push_back(entry.first);
    auto densities = acquire_scene_foliage(demand, limits, plan.chunks);
    REQUIRE(densities.status == scene_status::ready);
    auto whole =
        build_scene_foliage_kernel(plan, whole_product(plan.generation, plan.dependency_scope.surfaces.limits, false),
                                   std::make_shared<const scene_foliage_result>(std::move(densities)), {});
    REQUIRE(std::holds_alternative<kernel>(whole));
    return std::get<kernel>(std::move(whole));
}

bool off_raster(const scene_foliage_kernel& source, const scene_foliage_chunk_request& request) {
    const auto* layer = source.captured_layer(request.layer_id);
    if (!layer)
        return false;
    const khaoz::fp::FpScope fp;
    plant_chunk_view chunk({0, 0});
    chunk.layer = layer->description;
    chunk.chunk = request.key;
    const auto rectangle = plant_chunk_rectangle(fp, chunk);
    return rectangle && plant_known_off_raster(fp, *layer->description, *rectangle);
}

scene_plant_limits whole_plant_limits() {
    constexpr auto wide = std::numeric_limits<std::int32_t>::max();
    constexpr auto bytes = std::numeric_limits<std::int64_t>::max();
    return {{wide, wide, wide, wide, wide, wide, bytes}, bytes, wide, nullptr, std::numeric_limits<std::size_t>::max()};
}

bool same_plant(const plant_columns& first, const plant_columns& second, std::size_t at) {
    const auto bits = [](float value) { return std::bit_cast<std::uint32_t>(value); };
    const auto vector_bits = [&](const auto& left, const auto& right) {
        return bits(left.x) == bits(right.x) && bits(left.y) == bits(right.y) && bits(left.z) == bits(right.z);
    };
    const auto name = [](const auto& names, std::int32_t id) -> std::string_view {
        return id < 0 ? std::string_view{} : names.at(static_cast<std::size_t>(id));
    };
    const auto& a = first.transforms.at(at).rows;
    const auto& b = second.transforms.at(at).rows;
    const auto same_row = [&](const auto& left, const auto& right) {
        return std::ranges::equal(left, right, [&](float x, float y) { return bits(x) == bits(y); });
    };
    return first.xs.at(at) == second.xs.at(at) && first.zs.at(at) == second.zs.at(at) &&
           bits(first.ranks.at(at)) == bits(second.ranks.at(at)) &&
           vector_bits(first.positions.at(at), second.positions.at(at)) && std::ranges::equal(a, b, same_row) &&
           name(first.models, first.model_indices.at(at)) == name(second.models, second.model_indices.at(at)) &&
           name(first.supports, first.support_indices.at(at)) == name(second.supports, second.support_indices.at(at));
}

std::optional<comparison> compare_chunk(const scene_foliage_kernel& narrow, const scene_foliage_kernel& whole,
                                        const scene_foliage_chunk_request& request) {
    CAPTURE(request.layer_id);
    CAPTURE(request.key.x);
    CAPTURE(request.key.z);
    const auto expected = generate_scene_plant_chunk(whole, request.layer_id, request.key, whole_plant_limits());
    REQUIRE(expected.status == plant_status::complete);
    const auto actual = generate_scene_plant_chunk(narrow, request.layer_id, request.key);
    std::ostringstream where;
    where << "plants " << request.layer_id << '/' << request.key.x << '/' << request.key.z;
    if (actual.status == plant_status::capacity_exceeded)
        return comparison{outcome::narrow_limit, where.str() + " narrow limit"};
    if (actual.status != expected.status) {
        where << " status narrow=" << static_cast<unsigned>(actual.status)
              << " whole=" << static_cast<unsigned>(expected.status);
        return comparison{outcome::difference, where.str()};
    }
    const auto& first = actual.columns;
    const auto& second = expected.columns;
    std::size_t row = 0;
    while (row < first.xs.size() && row < second.xs.size() && same_plant(first, second, row))
        ++row;
    if (row == first.xs.size() && row == second.xs.size())
        return std::nullopt;
    const auto key = [&](const plant_columns& columns) {
        return row < columns.xs.size() ? std::to_string(columns.xs[row]) + ',' + std::to_string(columns.zs[row])
                                       : std::string("<absent>");
    };
    where << '[' << row << "] narrow(" << first.xs.size() << ")=" << key(first) << " whole(" << second.xs.size()
          << ")=" << key(second);
    return comparison{outcome::difference, where.str()};
}

} // namespace

std::optional<comparison> compare_plants(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                                         const scene_scope& scope) {
    if (!source->foliage_source() ||
        (static_cast<unsigned>(scope.channels) & static_cast<unsigned>(scene_channels::foliage)) == 0)
        return std::nullopt;
    auto planned = plan_scene_foliage(map, source, scope);
    if (const auto* failure = std::get_if<scene_foliage_window_failure>(&planned))
        return refused(*failure, "plant planning");
    auto& plan = std::get<scene_foliage_window>(planned);
    if (plan.chunks.empty())
        return std::nullopt;
    const auto wide = whole_kernel(plan);
    const auto narrow =
        acquire_scene(map, source, plan.dependency_scope, {}, scene_acquisition_foliage{plan.demand(), plan.chunks});
    if (!narrow.scene) {
        const auto result =
            narrow.status == scoped_scene_status::capacity_exceeded ? outcome::narrow_limit : outcome::difference;
        std::ostringstream text;
        text << "plant scene status narrow=" << static_cast<unsigned>(narrow.status) << " whole=Complete";
        if (narrow.detail)
            text << " reason=" << static_cast<unsigned>(narrow.detail->reason)
                 << " surface=" << narrow.detail->surface_id().view() << " budget=" << narrow.detail->budget().view();
        return comparison{result, text.str()};
    }
    const auto built =
        build_scene_foliage_kernel(plan, narrow.scene->product_owner(), narrow.scene->foliage_owner(), {});
    if (const auto* failure = std::get_if<scene_foliage_window_failure>(&built))
        return refused(*failure, "plant inputs");
    const auto& kernel_source = *std::get<kernel>(built);
    for (const auto& chunk : plan.chunks) {
        if (off_raster(*wide, chunk))
            continue;
        if (auto delta = compare_chunk(kernel_source, *wide, chunk))
            return delta;
    }
    return std::nullopt;
}

} // namespace map_window_oracle
