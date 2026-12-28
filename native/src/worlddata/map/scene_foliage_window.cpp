#include "scene_foliage_window.hpp"

#include "answer_errors.hpp"
#include "plant_raster.hpp"
#include "scene_capture_checks.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <filesystem>
#include <limits>
#include <set>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

enum class raster_axis : std::uint8_t { x, z };

class chunk_axis {
  public:
    chunk_axis(const foliage::layer& layer, raster_axis axis) noexcept
        : origin_(axis == raster_axis::x ? layer.origin_x : layer.origin_z),
          metres_(32.0 * static_cast<double>(layer.cell_size)) {}

    [[nodiscard]] float edge(std::int64_t index) const noexcept {
        return static_cast<float>(static_cast<double>(origin_) + static_cast<double>(index) * metres_);
    }

    [[nodiscard]] std::int32_t owner(float point) const {
        const auto approximate = std::floor((static_cast<double>(point) - origin_) / metres_);
        if (approximate >= std::numeric_limits<std::int32_t>::min() &&
            approximate <= std::numeric_limits<std::int32_t>::max()) {
            const auto candidate = static_cast<std::int64_t>(approximate);
            if (edge(candidate) <= point && point < edge(candidate + 1))
                return static_cast<std::int32_t>(candidate);
        }
        auto low = static_cast<std::int64_t>(std::numeric_limits<std::int32_t>::min());
        auto high = static_cast<std::int64_t>(std::numeric_limits<std::int32_t>::max()) + 1;
        while (low < high) {
            const auto middle = low + (high - low) / 2;
            if (edge(middle) > point)
                high = middle;
            else
                low = middle + 1;
        }
        const auto candidate = low - 1;
        if (candidate < std::numeric_limits<std::int32_t>::min() || !(point < edge(candidate + 1)))
            throw not_exact(exact_status::overflow);
        return static_cast<std::int32_t>(candidate);
    }

  private:
    float origin_;
    double metres_;
};

[[noreturn]] void capacity(std::string_view name, scene_capacity_demand demand) {
    auto error = refusal(reason::work_capacity_exceeded).budget(name).limit(demand.allowance);
    if (demand.requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
        error.actual_count(static_cast<std::int64_t>(demand.requested));
    throw limit_reached(std::move(error));
}

class window_planner {
  public:
    window_planner(const fp::FpScope& scope, scene_foliage_window& output, scene_demand_limits limits,
                   space_query_limits query_limits)
        : scope_(scope), output_(output), limits_(limits),
          foliage_limits_(limits.foliage.value_or(scene_foliage_limits{})), query_limits_(query_limits) {}

    [[nodiscard]] std::optional<foliage_bounds> run(foliage_bounds bounds) {
        if (const auto* foliage = output_.generation->lease().picture().root->foliage())
            for (const auto& layer : foliage->layers)
                layer_chunks(layer, bounds);
        return reads_;
    }

  private:
    void layer_chunks(const foliage::layer& layer, foliage_bounds bounds) {
        if (bounds.min_x >= bounds.max_x || bounds.min_z >= bounds.max_z)
            return;
        const auto& assets = output_.generation->assets().graph();
        const auto radius = scene_value(scene_foliage_radius(layer, assets));
        const chunk_axis x_axis(layer, raster_axis::x), z_axis(layer, raster_axis::z);
        constexpr auto down = -std::numeric_limits<float>::infinity();
        const auto first_x = x_axis.owner(foliage_outward(bounds.min_x - radius, true));
        const auto first_z = z_axis.owner(foliage_outward(bounds.min_z - radius, true));
        const auto last_x = x_axis.owner(std::nextafter(foliage_outward(bounds.max_x + radius, false), down));
        const auto last_z = z_axis.owner(std::nextafter(foliage_outward(bounds.max_z + radius, false), down));
        for (auto z = first_z; z <= last_z;) {
            for (auto x = first_x; x <= last_x;) {
                chunk(layer, {x, z});
                if (x == last_x)
                    break;
                x = x_axis.owner(x_axis.edge(static_cast<std::int64_t>(x) + 1));
            }
            if (z == last_z)
                break;
            z = z_axis.owner(z_axis.edge(static_cast<std::int64_t>(z) + 1));
        }
    }

    void chunk(const foliage::layer& layer, foliage::coord key) {
        const auto count = ++output_.chunk_descriptors;
        if (count > static_cast<std::uint64_t>(foliage_limits_.chunks))
            capacity("MaxChunkDescriptors", {count, foliage_limits_.chunks});
        const auto bytes = output_.prepared_bytes + 128U;
        if (bytes > static_cast<std::uint64_t>(limits_.prepared_bytes))
            capacity("MaxPreparedBytes", {bytes, limits_.prepared_bytes});
        output_.prepared_bytes = bytes;
        output_.chunks.push_back({layer.id, key});
        plant_chunk_view input({0, 0});
        input.layer = &layer;
        input.chunk = key;
        const auto rect = plant_chunk_rectangle(scope_, input);
        if (!rect)
            throw not_exact(exact_status::overflow);
        if (plant_known_off_raster(scope_, layer, *rect))
            return;
        const auto& metadata = output_.generation->foliage_metadata();
        const auto floors = metadata.floors_for(scope_, layer, key);
        const auto halo = 3.0 * floors.cell + 0.01 + floors.clearance;
        const auto read_scope = foliage_scope(
            foliage_bounds{rect->min_x, rect->min_z, rect->max_x, rect->max_z}.padded(halo), query_limits_);
        membership_rect read{};
        require(scope_rectangle(read_scope, read));
        const auto world = foliage_envelope(scope_, read);
        reads_ = reads_ ? reads_->united(world) : world;
        for (const auto owner : metadata.owners_for(scope_, layer, read)) {
            add_owner(owner);
            if (!seats_.contains(owner))
                if (const auto seat = metadata.seat_for(scope_, layer, owner, query_limits_)) {
                    seats_.insert(owner);
                    output_.seats.push_back(*seat);
                }
        }
        if (!layer.support.id.empty())
            add_owner({layer.support.kind == foliage::support_kind::surface ? "Surface" : "Record", layer.support.id});
    }

    void add_owner(scene_dependency_key owner) {
        if (owners_.insert(owner).second)
            output_.owners.push_back(owner);
    }

    const fp::FpScope& scope_;
    scene_foliage_window& output_;
    scene_demand_limits limits_;
    scene_foliage_limits foliage_limits_;
    space_query_limits query_limits_;
    std::optional<foliage_bounds> reads_;
    std::set<scene_dependency_key, scene_key_less> owners_;
    std::set<scene_dependency_key, scene_key_less> seats_;
};

} // namespace

scene_foliage_window_result plan_scene_foliage(const open_map& map, std::shared_ptr<const scene_generation> generation,
                                               const scene_scope& scope, scene_demand_limits limits) noexcept {
    scene_foliage_window result{std::move(generation), {}, {}, {}, {}, {}};
    const auto failed = [&](scene_status status, std::optional<refusal> detail = {}) {
        return scene_foliage_window_failure{status, std::move(detail), result.chunk_descriptors};
    };
    try {
        if (!result.generation || limits.prepared_bytes < 0)
            return failed(scene_status::invalid, refusal(reason::value_outside_range).operation("FoliageWindow"));
        if (!limits.foliage)
            limits.foliage.emplace();
        result.limits = limits;
        const auto foliage = limits.foliage.value_or(scene_foliage_limits{});
        if (foliage.source_bytes < 0 || foliage.chunks < 0 || foliage.placements < 0 || foliage.patches < 0 ||
            foliage.paint_targets < 0)
            return failed(scene_status::invalid, refusal(reason::value_outside_range).operation("FoliageWindow"));
        const fp::FpScope fp;
        const auto draw = scene_discovery_bounds(scope);
        scene_scan manifest({.scanned_bytes = std::numeric_limits<std::int64_t>::max()});
        attest_scene_manifest(map, result.generation->lease(), manifest);
        const foliage_bounds discovery{draw.min_x, draw.min_z, draw.max_x, draw.max_z};
        const auto reads = window_planner(fp, result, limits, scope.surfaces.limits).run(discovery);
        const auto bounds = reads.value_or(discovery);
        const auto channels = reads ? static_cast<scene_channels>(static_cast<unsigned>(scene_channels::terrain) |
                                                                  static_cast<unsigned>(scene_channels::rooms) |
                                                                  static_cast<unsigned>(scene_channels::annotations))
                                    : scene_channels::none;
        result.dependency_scope = {
            foliage_scope(bounds, scope.surfaces.limits),
            {bounds.min_x, scope.draw.min_y, bounds.min_z, bounds.max_x, scope.draw.max_y, bounds.max_z},
            channels};
        result.scope_digest = scene_scope_identity(fp, scope, scene_value(scope_digest(scope.surfaces)));
        return result;
    } catch (scene_refused& error) {
        return failed(error.status, std::move(error.detail));
    } catch (refusal_error& error) {
        return failed(scene_classify(error.detail), std::move(error.detail));
    } catch (limit_reached& error) {
        return failed(scene_status::capacity_exceeded, std::move(error.detail));
    } catch (const not_exact&) {
        return failed(scene_status::not_representable);
    } catch (const std::bad_alloc&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    } catch (const std::length_error&) {
        return failed(scene_status::out_of_memory, refusal(reason::out_of_memory));
    } catch (const std::filesystem::filesystem_error&) {
        return failed(scene_status::corrupt);
    }
}

} // namespace khaoz::worlddata::map
