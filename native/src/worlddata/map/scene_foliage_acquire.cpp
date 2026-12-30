#include "scene_foliage_acquire.hpp"

#include "answer_errors.hpp"
#include "plant_raster.hpp"
#include "scene_capture_checks.hpp"
#include "scene_metadata_bytes.hpp"

#include "common/fp_scope.hpp"

#include <limits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct coord_less {
    bool operator()(foliage::coord left, foliage::coord right) const noexcept { return foliage::before(left, right); }
};

struct layer_demands {
    const foliage::layer* layer;
    std::set<foliage::coord, coord_less> seen;
    std::vector<foliage::coord> chunks;
};

std::string chunk_id(std::string_view layer, foliage::coord key) {
    std::string result(layer);
    return result.append("/").append(std::to_string(key.x)).append("/").append(std::to_string(key.z));
}

struct scene_foliage_work {
    scene_demand_limits limits;
    std::uint64_t chunks = 0;
    scene_acquisition_admission::workspace* workspace{};
    scene_acquisition_admission* shared{};

    struct consumption {
        std::uint64_t used;
        std::uint64_t amount;
        std::int64_t maximum;
    };

    static void require(std::string_view limit, consumption work) {
        const auto requested = work.used + work.amount;
        if (work.maximum >= 0 && requested >= work.used && requested <= static_cast<std::uint64_t>(work.maximum))
            return;
        auto detail = refusal(reason::work_capacity_exceeded).budget(limit).limit(work.maximum);
        if (requested >= work.used && requested <= static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max()))
            detail.actual_count(static_cast<std::int64_t>(requested));
        throw limit_reached(std::move(detail));
    }

    void before_chunk(std::uint64_t rows) {
        require("MaxSelectedResources", {rows, 1, limits.selected_resources});
        if (limits.foliage)
            require("MaxChunkDescriptors", {chunks, 1, limits.foliage->chunks});
        ++chunks;
    }

    void before_input(scene_foliage_result& result, std::uint64_t bytes) {
        if (shared)
            shared->require_source(bytes);
        if (limits.foliage)
            require("MaxSourceUtf8Bytes", {result.source_bytes, bytes, limits.foliage->source_bytes});
        require("MaxPreparedBytes", {result.prepared_bytes, bytes, limits.prepared_bytes});
        if (workspace)
            workspace->reserve(bytes);
        result.source_bytes += bytes;
        result.prepared_bytes += bytes;
        if (shared)
            shared->record_source(bytes);
    }
};

class scene_foliage_acquisition {
  public:
    scene_foliage_acquisition(const scene_demand_result& demand, scene_foliage_result& result,
                              scene_demand_limits limits, scene_acquisition_admission* shared,
                              scene_acquisition_admission::workspace* workspace)
        : demand_(demand), result_(result), work_{limits, 0, workspace, shared}, shared_(shared),
          required_(demand.required.begin(), demand.required.end()) {
        result_.prepared_bytes = demand.discovery_bytes;
        result_.source_bytes = demand.source_bytes;
        for (const auto key : demand.required)
            if (key.kind == "Foliage")
                ++work_.chunks;
    }

    void run(std::optional<std::span<const scene_foliage_chunk_request>> requests) {
        if (demand_.status != scene_status::ready)
            throw scene_refused{demand_.status, demand_.detail};
        if (!result_.generation || !result_.generation->foliage_source())
            return;
        const auto& source = *result_.generation->foliage_source();
        if (requests) {
            for (const auto request : *requests) {
                const auto* layer = source.find_layer(request.layer_id);
                if (!layer)
                    throw scene_refused{scene_status::missing,
                                        refusal(reason::reference_missing).layer_id(request.layer_id)};
                add(*layer, request.key);
            }
        } else {
            const auto& chunks = result_.generation->contents().foliage_chunks;
            for (const auto id : demand_.foliage_selection) {
                const auto found = chunks.find(id);
                if (found == chunks.end())
                    throw scene_refused{scene_status::missing, refusal(reason::reference_missing).entity_id(id)};
                add(*found->second.first, found->second.second);
            }
        }
        const fp::FpScope scope;
        for (const auto& group : groups_)
            resolve(scope, source, group);
        if (!result_.unavailable.empty())
            throw scene_refused{scene_status::incomplete, std::move(result_.detail)};
    }

    void publish() {
        result_.required.assign(required_.begin(), required_.end());
        result_.names = std::move(names_);
        std::ranges::sort(result_.present, scene_key_less{});
        std::ranges::sort(result_.empty, scene_key_less{});
        std::ranges::sort(result_.unavailable, scene_key_less{});
    }

  private:
    void add(const foliage::layer& layer, foliage::coord key) {
        const auto [which, fresh] = by_layer_.try_emplace(layer.id, groups_.size());
        if (fresh)
            groups_.push_back({&layer, {}, {}});
        auto& group = groups_[which->second];
        if (group.seen.insert(key).second)
            group.chunks.push_back(key);
    }

    scene_dependency_key require(const foliage::layer& layer, foliage::coord key) {
        const auto id = chunk_id(layer.id, key);
        const auto previous = required_.find({"Foliage", id});
        if (previous != required_.end())
            return *previous;
        if (shared_)
            shared_->before_resource("Foliage", id);
        work_.before_chunk(required_.size());
        if (!names_)
            names_ = std::make_shared<std::set<std::string, ordinal_less>>();
        const scene_dependency_key selected{"Foliage", *names_->insert(id).first};
        required_.insert(selected);
        return selected;
    }

    void resolve(const fp::FpScope& scope, const foliage::foliage_pack_source& source, const layer_demands& request) {
        auto& layer = result_.layers.emplace_back(scene_foliage_layer{request.layer, {}, {}});
        std::set<foliage::coord, coord_less> seen;
        const auto& description = *request.layer;
        for (const auto rect : request.chunks)
            if (const auto area = plant_density_dependencies(scope, description, rect))
                for (auto z = area->minimum.z; z <= area->maximum.z; ++z)
                    for (auto x = area->minimum.x; x <= area->maximum.x; ++x)
                        if (seen.insert({x, z}).second)
                            acquire_one(source, description, {x, z}, layer);
        const auto metadata = static_cast<std::uint64_t>(scene_value(scene_foliage_bytes(description)));
        work_.before_input(result_, metadata - 80U * description.chunks.size() + 80U * seen.size());
        std::ranges::sort(layer.advertised, foliage::before, &foliage::chunk::key);
        std::ranges::sort(layer.densities, foliage::before, [](const auto& row) { return row.chunk->key; });
    }

    void acquire_one(const foliage::foliage_pack_source& source, const foliage::layer& description, foliage::coord key,
                     scene_foliage_layer& layer) {
        const auto required = require(description, key);
        const auto named = source.lookup(description.id, key);
        if (!named) {
            result_.empty.push_back(required);
            return;
        }
        const auto initial = result_.prepared_bytes;
        const auto stored = named->stored;
        const auto bytes = stored ? static_cast<std::uint64_t>(stored->byte_length) +
                                        static_cast<std::uint64_t>(stored->chunk_count) * foliage::density_bytes
                                  : foliage::density_bytes;
        work_.before_input(result_, bytes);
        ++result_.payload_reads;
        auto read = source.read(description.id, key, result_.file_reads);
        if (read.status == foliage::density_read_status::out_of_memory)
            throw scene_refused{scene_status::out_of_memory, std::move(read.detail)};
        if (read.status != foliage::density_read_status::found) {
            result_.prepared_bytes = initial;
            if (work_.workspace)
                work_.workspace->release(bytes);
            if (result_.unavailable.empty())
                result_.detail = std::move(read.detail);
            result_.unavailable.push_back(required);
            return;
        }
        result_.prepared_bytes = initial + foliage::density_bytes;
        if (work_.workspace)
            work_.workspace->release(bytes - foliage::density_bytes);
        layer.advertised.push_back(named->declared);
        layer.densities.push_back(std::move(read));
        result_.present.push_back(required);
    }

    const scene_demand_result& demand_;
    scene_foliage_result& result_;
    scene_foliage_work work_;
    scene_acquisition_admission* shared_;
    std::set<scene_dependency_key, scene_key_less> required_;
    std::shared_ptr<std::set<std::string, ordinal_less>> names_;
    std::map<std::string_view, std::size_t, ordinal_less> by_layer_;
    std::vector<layer_demands> groups_;
};

} // namespace

scene_foliage_result acquire_scene_foliage(const scene_demand_result& demand, scene_demand_limits limits,
                                           std::optional<std::span<const scene_foliage_chunk_request>> requests,
                                           scene_acquisition_admission* shared,
                                           scene_acquisition_admission::workspace* workspace) noexcept {
    scene_foliage_result result{};
    result.generation = demand.backing;
    result.discovery_names = demand.retained_names;
    try {
        scene_foliage_acquisition acquisition(demand, result, limits, shared, workspace);
        try {
            acquisition.run(requests);
        } catch (scene_refused& failed) {
            result.status = failed.status;
            result.detail = std::move(failed.detail);
            result.layers.clear();
        } catch (limit_reached& failed) {
            result.status = scene_classify(failed.detail);
            result.detail = std::move(failed.detail);
            result.layers.clear();
        } catch (refusal_error& failed) {
            result.status = scene_classify(failed.detail);
            result.detail = std::move(failed.detail);
            result.layers.clear();
        }
        acquisition.publish();
    } catch (const std::bad_alloc&) {
        result = {};
        result.status = scene_status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        result = {};
        result.status = scene_status::out_of_memory;
        result.detail = refusal(reason::out_of_memory);
    }
    return result;
}

} // namespace khaoz::worlddata::map
