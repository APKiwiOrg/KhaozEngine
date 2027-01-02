#include "map_window_oracle_plants.hpp"
#include "map_window_oracle_raw.hpp"
#include "map_window_oracle_refusals.hpp"

#include "map_window_oracle_content.hpp"

#include "worlddata/map/plant_raster.hpp"
#include "worlddata/map/scene_acquisition.hpp"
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
#include <ostream>
#include <set>
#include <span>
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

bool same_chunk(const scene_foliage_chunk_request& left, const scene_foliage_chunk_request& right) {
    return left.layer_id == right.layer_id && left.key.x == right.key.x && left.key.z == right.key.z;
}

std::variant<kernel, comparison> whole_kernel(scene_foliage_window& plan,
                                              std::shared_ptr<const effective_product> product) {
    const auto limits = whole_limits().demand;
    plan.limits = limits;
    plan.dependency_scope.surfaces.limits = whole_query();
    scene_demand_result demand;
    demand.backing = plan.generation;
    for (const auto& entry : plan.generation->contents().foliage_chunks) {
        const auto& [layer, position] = entry.second;
        const scene_foliage_chunk_request chunk{layer->id, position};
        if (std::ranges::none_of(plan.chunks, [&](const auto& requested) { return same_chunk(chunk, requested); }))
            plan.chunks.push_back(chunk);
    }
    auto densities = acquire_scene_foliage(demand, limits, plan.chunks);
    if (densities.status != scene_status::ready) {
        const auto failure = refused({densities.status, densities.detail}, "whole plant densities");
        return comparison{outcome::difference, failure.description, {}, failure.description};
    }
    auto whole = build_scene_foliage_kernel(plan, std::move(product),
                                            std::make_shared<const scene_foliage_result>(std::move(densities)), {});
    if (const auto* denied = std::get_if<scene_foliage_window_failure>(&whole)) {
        const auto failure = refused(*denied, "whole plant inputs");
        return comparison{outcome::difference, failure.description, {}, failure.description};
    }
    return std::get<kernel>(std::move(whole));
}

std::optional<plant_rect> rectangle_of(const foliage::layer& layer, const scene_foliage_chunk_request& request) {
    const khaoz::fp::FpScope fp;
    plant_chunk_view chunk({0, 0});
    chunk.layer = &layer;
    chunk.chunk = request.key;
    return plant_chunk_rectangle(fp, chunk);
}

bool off_raster(const scene_foliage_kernel& source, const scene_foliage_chunk_request& request) {
    const auto* layer = source.captured_layer(request.layer_id);
    if (!layer)
        return false;
    const auto rectangle = rectangle_of(*layer->description, request);
    const khaoz::fp::FpScope fp;
    return rectangle && plant_known_off_raster(fp, *layer->description, *rectangle);
}

bool inside_draw_box(const scene_foliage_kernel& source, const scene_foliage_chunk_request& request,
                     const scene_box& draw) {
    const auto* layer = source.captured_layer(request.layer_id);
    const auto rectangle = layer ? rectangle_of(*layer->description, request) : std::nullopt;
    return !rectangle || (rectangle->min_x < draw.max_x && draw.min_x < rectangle->max_x &&
                          rectangle->min_z < draw.max_z && draw.min_z < rectangle->max_z);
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

std::string_view plant_status_name(plant_status status) {
    switch (status) {
    case plant_status::complete:
        return "Complete";
    case plant_status::missing_support:
        return "MissingSupport";
    case plant_status::unavailable:
        return "Unavailable";
    case plant_status::partial_residency:
        return "PartialResidency";
    case plant_status::ambiguous:
        return "Ambiguous";
    case plant_status::capacity_exceeded:
        return "CapacityExceeded";
    case plant_status::not_representable:
        return "NotRepresentable";
    case plant_status::invalid:
        return "Invalid";
    }
    return "Unknown";
}

struct authored_plant_input {
    const scene_foliage_kernel& kernel;
    const map_effective_view& view;
};

std::optional<comparison> compare_chunk(const scene_foliage_kernel& narrow, const authored_plant_input& whole,
                                        const scene_foliage_chunk_request& request, const window_case& window,
                                        bool& origin_plant, compared_content& compared) {
    CAPTURE(request.layer_id);
    CAPTURE(request.key.x);
    CAPTURE(request.key.z);
    const auto expected =
        generate_scene_plant_chunk(whole.kernel, request.layer_id, request.key, whole.view, whole_plant_limits());
    origin_plant |= std::ranges::any_of(expected.columns.positions, [](const auto& point) {
        return 0 <= point.x && point.x <= 1 && 0 <= point.z && point.z <= 1;
    });
    const auto actual = generate_scene_plant_chunk(narrow, request.layer_id, request.key);
    std::ostringstream where;
    where << "plants " << request.layer_id << '/' << request.key.x << '/' << request.key.z;
    if (expected.status != plant_status::complete) {
        const auto name = plant_status_name(expected.status);
        where << " status narrow=" << plant_status_name(actual.status) << " whole=" << name;
        if (expected.refusal)
            where << " whole-reason=" << static_cast<unsigned>(*expected.refusal);
        const bool valid =
            (expected.status == plant_status::ambiguous || expected.status == plant_status::capacity_exceeded ||
             expected.status == plant_status::not_representable || expected.status == plant_status::unavailable) &&
            (!expected.refusal || valid_window_refusal(*expected.refusal));
        const bool matching = valid && actual.status == expected.status && actual.refusal == expected.refusal;
        const auto state = matching                                                    ? outcome::whole_refusal
                           : valid && actual.status == plant_status::capacity_exceeded ? outcome::narrow_limit
                                                                                       : outcome::difference;
        return comparison{state, where.str(), {}, "plants " + std::string(name)};
    }
    if (actual.status == plant_status::capacity_exceeded)
        return comparison{outcome::narrow_limit, where.str() + " narrow limit"};
    if (actual.status != expected.status) {
        where << " status narrow=" << plant_status_name(actual.status) << " whole=Complete";
        return comparison{outcome::difference, where.str()};
    }
    const auto& first = actual.columns;
    const auto& second = expected.columns;
    if (window.report_plant_partitions) {
        const auto& draw = window.scope.draw;
        const auto inside = [&](const auto& point) {
            return draw.min_x <= point.x && point.x <= draw.max_x && draw.min_z <= point.z && point.z <= draw.max_z;
        };
        const auto narrow_inside = static_cast<std::size_t>(std::ranges::count_if(first.positions, inside));
        const auto whole_inside = static_cast<std::size_t>(std::ranges::count_if(second.positions, inside));
        REQUIRE_MESSAGE((whole_inside != 0 && whole_inside < second.positions.size()),
                        "The control chunk must give plants on both sides of this window");
        MESSAGE(where.str() << " narrow-inside=" << narrow_inside << " narrow-outside="
                            << first.positions.size() - narrow_inside << " whole-inside=" << whole_inside
                            << " whole-outside=" << second.positions.size() - whole_inside);
    }
    std::size_t row = 0;
    membership_rect physical;
    const auto representable = scope_rectangle(window.scope.surfaces, physical) == exact_status::ok;
    while (row < first.xs.size() && row < second.xs.size() && same_plant(first, second, row)) {
        const auto& point = first.positions[row];
        if (representable && window_contains(physical, point.x, point.z))
            ++compared[compared_kind::plants];
        ++row;
    }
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

std::optional<comparison> missing_plants(const authored_plant_input& source,
                                         std::span<const scene_foliage_chunk_request> planned, const scene_box& draw,
                                         std::span<const scene_foliage_chunk_request> whole) {
    for (const auto& chunk : whole) {
        if (std::ranges::any_of(planned, [&](const auto& near) { return same_chunk(chunk, near); }) ||
            off_raster(source.kernel, chunk))
            continue;
        const auto generated =
            generate_scene_plant_chunk(source.kernel, chunk.layer_id, chunk.key, source.view, whole_plant_limits());
        if (generated.status != plant_status::complete) {
            if (!inside_draw_box(source.kernel, chunk, draw))
                continue;
            std::ostringstream text;
            text << "plants " << chunk.layer_id << '/' << chunk.key.x << '/' << chunk.key.z
                 << " missing chunk that the whole map refuses as " << plant_status_name(generated.status);
            return comparison{outcome::difference, text.str()};
        }
        const auto& points = generated.columns.positions;
        const auto at = std::ranges::find_if(points, [&](const auto& point) {
            return draw.min_x <= point.x && point.x <= draw.max_x && draw.min_z <= point.z && point.z <= draw.max_z;
        });
        if (at != points.end()) {
            std::ostringstream text;
            text << "plants " << chunk.layer_id << '/' << chunk.key.x << '/' << chunk.key.z
                 << " missing chunk with a plant at " << at->x << ',' << at->y << ',' << at->z;
            return comparison{outcome::difference, text.str()};
        }
    }
    return std::nullopt;
}

} // namespace

std::optional<comparison> compare_plants(const open_map& map, const std::shared_ptr<const scene_generation>& source,
                                         const window_case& window, compared_content& compared) {
    const auto& scope = window.scope;
    if (!source->foliage_source() ||
        (static_cast<unsigned>(scope.channels) & static_cast<unsigned>(scene_channels::foliage)) == 0)
        return std::nullopt;
    auto planned = plan_scene_foliage(map, source, scope);
    if (const auto* failure = std::get_if<scene_foliage_window_failure>(&planned))
        return refused(*failure, "plant planning");
    auto& plan = std::get<scene_foliage_window>(planned);
    auto wide_plan = plan;
    const auto product = whole_product(source, whole_query(), false);
    const authored_topology reference(product->context().source(), plan.dependency_scope.surfaces);
    const auto found = whole_kernel(wide_plan, product);
    if (const auto* failure = std::get_if<comparison>(&found))
        return *failure;
    const auto& wide = std::get<kernel>(found);
    const authored_plant_input authored{*wide, reference.view()};
    if (auto missing = missing_plants(authored, plan.chunks, scope.draw, wide_plan.chunks))
        return missing;
    if (plan.chunks.empty()) {
        REQUIRE_FALSE(window.needs_plant_at_origin);
        return std::nullopt;
    }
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
    bool origin_plant = false;
    std::optional<comparison> refusal;
    std::set<std::string> refusals;
    for (const auto& chunk : plan.chunks) {
        if (off_raster(*wide, chunk))
            continue;
        if (auto delta = compare_chunk(kernel_source, authored, chunk, window, origin_plant, compared)) {
            if (delta->result != outcome::whole_refusal)
                return delta;
            if (!refusals.insert(delta->whole_problem).second)
                continue;
            if (!refusal) {
                refusal = std::move(delta);
            } else {
                refusal->whole_problem += '\n' + delta->whole_problem;
                refusal->description += ' ' + delta->description;
            }
        }
    }
    if (window.needs_plant_at_origin)
        REQUIRE_MESSAGE(origin_plant, "The whole map must place a plant inside the control mask's square metre");
    return refusal;
}

} // namespace map_window_oracle
