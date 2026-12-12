#include "khaoz/worlddata/terrain_read.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "sculpt.hpp"

#include <atomic>
#include <bit>
#include <cmath>
#include <condition_variable>
#include <limits>
#include <set>
#include <utility>

namespace khaoz::worlddata::terrain {
namespace {

constexpr uint16_t chunk_product_kind = 3;
constexpr auto sample_bytes = sizeof(float) + sizeof(vec3) + sizeof(biome_weights);
constexpr auto max_samples = static_cast<std::size_t>(std::numeric_limits<std::ptrdiff_t>::max()) / sample_bytes;

product_key chunk_key(chunk_grid_request request) noexcept {
    return {config_key.area, chunk_product_kind, request.origin_cell_x, request.origin_cell_z, request.resolution};
}

struct chunk_positions {
    const fp::FpScope& scope;
    chunk_grid_request request;

    template <class Visit> void for_each(Visit visit) const {
        for (uint32_t iz = 0; iz <= request.resolution; ++iz)
            for (uint32_t ix = 0; ix <= request.resolution; ++ix)
                visit(sample_position(scope, request, ix, iz));
    }
};

std::vector<block_key> chunk_inputs(const chunk_positions& positions, float cell_size) {
    if (cell_size <= 0.0f)
        return {config_key, sculpt_metadata_key};

    std::set<block_key> inputs{config_key, sculpt_metadata_key};
    const auto track_sculpt = [&](point position) {
        const auto keys = sculpt_input_tiles(position, cell_size);
        inputs.insert(keys.begin(), keys.end());
    };
    positions.for_each([&](point position) {
        track_sculpt(position);
        for (const auto tap : normal_taps(position, cell_size))
            track_sculpt(tap);
    });
    return {inputs.begin(), inputs.end()};
}

class chunk_read_scope {
  public:
    struct identity {
        const chunk_sample_cache* cache;
        product_key key;
        const version* snapshot;

        bool operator==(const identity&) const = default;
    };

    explicit chunk_read_scope(identity request) noexcept
        : request_(request), previous_(std::exchange(current_, this)) {}
    ~chunk_read_scope() { current_ = previous_; }

    chunk_read_scope(const chunk_read_scope&) = delete;
    chunk_read_scope& operator=(const chunk_read_scope&) = delete;

    static bool contains(const identity& request) noexcept {
        for (auto* active = current_; active; active = active->previous_)
            if (active->request_ == request)
                return true;
        return false;
    }

  private:
    inline static thread_local const chunk_read_scope* current_ = nullptr;

    identity request_;
    const chunk_read_scope* previous_;
};

struct chunk_outcome {
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::shared_ptr<const chunk_sample_grid> grid;
};

class chunk_waiter {
  public:
    chunk_outcome receive() noexcept {
        std::unique_lock lock(mutex_);
        ready_.wait(lock, [&] { return completed_; });
        return std::move(outcome_);
    }

    void deliver(const chunk_outcome& outcome) noexcept {
        const std::scoped_lock lock(mutex_);
        outcome_ = outcome;
        completed_ = true;
        // The waiting caller can destroy its stack slot once this mutex is unlocked.
        ready_.notify_one();
    }

    chunk_waiter* next = nullptr;

  private:
    std::mutex mutex_;
    std::condition_variable ready_;
    chunk_outcome outcome_;
    bool completed_ = false;
};

} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Sample indices use the X, Z order of the grid.
point sample_position(const fp::FpScope&, chunk_grid_request request, uint32_t ix, uint32_t iz) noexcept {
    const auto scale = request.metres_per_origin_cell;
    const auto resolution = static_cast<float>(request.resolution);
    const point origin{static_cast<float>(request.origin_cell_x) * scale,
                       static_cast<float>(request.origin_cell_z) * scale};
    return {origin.x + (static_cast<float>(ix) / resolution) * scale,
            origin.z + (static_cast<float>(iz) / resolution) * scale};
}

struct chunk_sample_cache::flight {
    product_key key;
    uint64_t generation;
    flight* next = nullptr;
    chunk_waiter* waiters = nullptr;
    std::atomic<bool> retired{false};
};

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Chunk keys use the origin X, Z order.
void chunk_sample_cache::retire(int32_t x, int32_t z, uint32_t resolution) {
    const auto key = chunk_key({x, z, scale_, resolution});
    std::unique_lock lock(flights_mutex_);
    auto** slot = &flights_;
    while (auto* active = *slot) {
        if (active->key == key) {
            *slot = active->next;
            active->retired.store(true, std::memory_order_relaxed);
        } else {
            slot = &active->next;
        }
    }
    const auto detached = products_.detach<chunk_sample_grid>(key);
    lock.unlock();
}

khaoz_status read_chunk_samples(chunk_sample_cache& cache, const version_lease& snapshot, chunk_grid_request request,
                                std::shared_ptr<const chunk_sample_grid>& result,
                                chunk_sample_refusal& refusal) noexcept {
    const fp::FpScope scope;
    refusal = {};
    const auto reject = [&](chunk_sample_refusal_reason reason) {
        refusal = {request, reason};
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };

    const auto status = abi::guard([&]() -> khaoz_status {
        const auto scale = request.metres_per_origin_cell;
        const point origin{static_cast<float>(request.origin_cell_x) * scale,
                           static_cast<float>(request.origin_cell_z) * scale};
        if (!(scale > 0.0f) || scale != cache.scale_ || !std::isfinite(scale) || !std::isfinite(origin.x) ||
            !std::isfinite(origin.z) || !std::isfinite(origin.x + scale) || !std::isfinite(origin.z + scale))
            return reject(chunk_sample_refusal_reason::InvalidScale);

        const auto cols = static_cast<uint64_t>(request.resolution) + 1;
        if (request.resolution == 0 || cols > max_samples / cols)
            return reject(chunk_sample_refusal_reason::InvalidResolution);

        if (!snapshot.get())
            return KHAOZ_ERROR_STALE_HANDLE;
        const chunk_read_scope::identity requested{&cache, chunk_key(request), snapshot.get()};
        if (chunk_read_scope::contains(requested))
            return reject(chunk_sample_refusal_reason::ReentrantRead);
        const chunk_read_scope registration(requested);

        const auto requires_managed = managed_sampling_requirement(*snapshot);
        if (!requires_managed.has_value())
            return reject(chunk_sample_refusal_reason::MissingConfig);
        if (*requires_managed)
            return reject(chunk_sample_refusal_reason::RequiresManagedSampling);
        if (!cache.products_.bind_lineage(*snapshot))
            return KHAOZ_ERROR_WRONG_OWNER;

        // Stack registrations let readers join before dependency scans without allocating on warm reads.
        chunk_sample_cache::flight active{requested.key, snapshot->generation()};
        chunk_waiter waiting;
        bool joined = false;
        {
            const std::scoped_lock lock(cache.flights_mutex_);
            for (auto* pending = cache.flights_; pending; pending = pending->next) {
                if (pending->key != active.key || pending->generation != active.generation)
                    continue;
                waiting.next = pending->waiters;
                pending->waiters = &waiting;
                joined = true;
                break;
            }
            if (!joined) {
                active.next = cache.flights_;
                cache.flights_ = &active;
            }
        }

        if (joined) {
            if (cache.wait_observer_)
                cache.wait_observer_();
            auto completed = waiting.receive();
            result = std::move(completed.grid);
            return completed.status;
        }

        chunk_outcome built;
        built.status = abi::guard([&]() -> khaoz_status {
            const auto count = static_cast<std::size_t>(cols * cols);
            const auto cell_size = sculpt_cell_size(*snapshot);
            const chunk_positions positions{scope, request};
            built.grid = cache.products_.get_or_build<chunk_sample_grid>(
                active.key, std::bit_cast<uint32_t>(cell_size), *snapshot,
                [&] { return chunk_inputs(positions, cell_size); },
                [&](const version& source, uint64_t generation) {
                    auto grid = std::make_shared<chunk_sample_grid>();
                    grid->request_ = request;
                    grid->generation_ = generation;
                    grid->heights_.reserve(count);
                    grid->normals_.reserve(count);
                    grid->weights_.reserve(count);
                    positions.for_each([&](point position) {
                        grid->heights_.push_back(sample_height(scope, source, position.x, position.z));
                        grid->normals_.push_back(sample_normal(scope, source, position.x, position.z));
                        grid->weights_.push_back(sample_biomes(scope, source, position.z));
                    });
                    return grid;
                },
                &active.retired);
            return KHAOZ_OK;
        });
        {
            const std::scoped_lock lock(cache.flights_mutex_);
            auto** slot = &cache.flights_;
            while (*slot && *slot != &active)
                slot = &(*slot)->next;
            if (*slot)
                *slot = active.next;
        }
        for (auto* waiter = active.waiters; waiter;) {
            auto* next = waiter->next;
            waiter->deliver(built);
            waiter = next;
        }
        result = std::move(built.grid);
        return built.status;
    });
    if (status != KHAOZ_OK)
        result.reset();
    return status;
}

} // namespace khaoz::worlddata::terrain
