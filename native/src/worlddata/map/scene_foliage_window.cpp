#include "scene_foliage_window.hpp"

#include "answer_errors.hpp"
#include "plant_chunk_axis.hpp"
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

[[noreturn]] void capacity(std::string_view name, scene_capacity_demand demand) {
    auto error = refusal(reason::work_capacity_exceeded).budget(name).limit(demand.allowance);
    if (demand.requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
        error.actual_count(static_cast<std::int64_t>(demand.requested));
    throw limit_reached(std::move(error));
}

class window_planner {
  public:
    window_planner(const fp::FpScope& scope, scene_foliage_window& output, scene_demand_limits limits,
                   space_query_limits query_limits, std::int32_t owner_limit,
                   scene_acquisition_admission::workspace* workspace)
        : scope_(scope), output_(output), limits_(limits),
          foliage_limits_(limits.foliage.value_or(scene_foliage_limits{})), query_limits_(query_limits),
          owner_limit_(owner_limit), workspace_(workspace) {}

    [[nodiscard]] std::optional<foliage_bounds> run(foliage_bounds bounds) {
        if (const auto* foliage = output_.generation->root()->foliage())
            for (const auto& layer : foliage->layers)
                layer_chunks(layer, bounds);
        if (workspace_ != nullptr)
            workspace_->release(query_bytes_);
        return reads_;
    }

  private:
    void reserve(std::uint64_t bytes) {
        const auto planned = output_.prepared_bytes + query_bytes_ + bytes;
        if (workspace_ != nullptr)
            workspace_->reserve(bytes);
        else if (planned > static_cast<std::uint64_t>(limits_.prepared_bytes))
            capacity("MaxPreparedBytes", {planned, limits_.prepared_bytes});
    }

    void layer_chunks(const foliage::layer& layer, foliage_bounds bounds) {
        if (bounds.min_x >= bounds.max_x || bounds.min_z >= bounds.max_z)
            return;
        ++epoch_;
        binding_added_ = false;
        const auto first_chunk = output_.chunks.size();
        const auto& assets = output_.generation->assets().graph();
        const auto radius = scene_value(scene_foliage_radius(layer, assets));
        const plant_chunk_axis x_axis(layer, plant_axis::x), z_axis(layer, plant_axis::z);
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
        if (!queries_ready_)
            return;
        const auto* described = output_.generation->foliage_metadata().described(layer, queries());
        for (auto at = first_chunk; at < output_.chunks.size(); ++at)
            output_.chunks[at].layer = described;
    }

    [[nodiscard]] foliage_owner_queries queries() {
        const auto step = [](void* state, std::size_t steps) {
            auto& planner = *static_cast<window_planner*>(state);
            const auto maximum = static_cast<std::uint64_t>(planner.owner_limit_);
            if (steps > maximum - planner.output_.owner_candidates)
                capacity("MaxFoliageOwnerWork", {maximum + 1, planner.owner_limit_});
            planner.output_.owner_candidates += steps;
        };
        return {.placements = {placement_epochs_, epoch_, this, step},
                .layer_owners = {owner_epochs_, epoch_, this, step}};
    }

    void chunk(const foliage::layer& layer, foliage::coord key) {
        const auto count = ++output_.chunk_descriptors;
        if (count > static_cast<std::uint64_t>(foliage_limits_.chunks))
            capacity("MaxChunkDescriptors", {count, foliage_limits_.chunks});
        constexpr std::uint64_t descriptor_bytes = 128;
        reserve(descriptor_bytes);
        output_.prepared_bytes += descriptor_bytes;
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
        prepare_queries(metadata);
        const auto work = queries();
        const auto candidates = metadata.owners_for(scope_, layer, read, &work);
        output_.owner_key_visits += candidates.size();
        for (const auto owner : candidates) {
            add_owner(owner);
            if (!seats_.contains(owner))
                if (const auto seat = metadata.seat_for(scope_, layer, owner, query_limits_)) {
                    seats_.insert(owner);
                    output_.seats.push_back(*seat);
                }
        }
        if (!binding_added_ && !layer.support.id.empty()) {
            add_owner({layer.support.kind == foliage::support_kind::surface ? "Surface" : "Record", layer.support.id});
            binding_added_ = true;
        }
    }

    void prepare_queries(const scene_plants& metadata) {
        if (queries_ready_)
            return;
        const auto placements = metadata.placement_rows();
        const auto layer_owners = metadata.max_layer_owner_rows();
        const auto bytes = 4U * (placements + layer_owners);
        reserve(bytes);
        query_bytes_ = bytes;
        placement_epochs_.resize(placements);
        owner_epochs_.resize(layer_owners);
        queries_ready_ = true;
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
    std::int32_t owner_limit_;
    scene_acquisition_admission::workspace* workspace_;
    std::uint64_t query_bytes_ = 0;
    std::uint32_t epoch_ = 0;
    bool binding_added_ = false;
    bool queries_ready_ = false;
    std::vector<std::uint32_t> placement_epochs_;
    std::vector<std::uint32_t> owner_epochs_;
    std::optional<foliage_bounds> reads_;
    std::set<scene_dependency_key, scene_key_less> owners_;
    std::set<scene_dependency_key, scene_key_less> seats_;
};

} // namespace

scene_foliage_window_result plan_scene_foliage(scene_manifest manifest, std::shared_ptr<const scene_source> generation,
                                               const scene_scope& scope, scene_demand_limits limits,
                                               std::int32_t owner_limit,
                                               scene_acquisition_admission::workspace* workspace) noexcept {
    scene_foliage_window result{std::move(generation), {}, {}, {}, {}, {}};
    const auto failed = [&](scene_status status, std::optional<refusal> detail = {}) {
        return scene_foliage_window_failure{status, std::move(detail), result.chunk_descriptors};
    };
    try {
        if (!result.generation || limits.prepared_bytes < 0 || owner_limit < 0)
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
        manifest.before_reads(*result.generation);
        const foliage_bounds discovery{draw.min_x, draw.min_z, draw.max_x, draw.max_z};
        const auto reads =
            window_planner(fp, result, limits, scope.surfaces.limits, owner_limit, workspace).run(discovery);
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
