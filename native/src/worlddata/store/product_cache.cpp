#include "product_cache.hpp"

#include <algorithm>

namespace khaoz::worlddata {
namespace {

bool same_owner(const auto& reference, const auto& owner) noexcept {
    return !reference.owner_before(owner) && !owner.owner_before(reference);
}

class flight_wait {
  public:
    flight_wait(std::thread::id builder_id, const std::atomic<bool>& completion)
        : waiter_(std::this_thread::get_id()), builder_(builder_id), ready_(completion) {
        std::scoped_lock lock(mutex_);
        if (ready_.load(std::memory_order_acquire))
            return;

        // A thread has one blocking wait, so following live builder edges detects cycles across keys and caches.
        auto next_builder = builder_;
        while (next_builder != waiter_) {
            auto* edge = first_;
            while (edge && (edge->waiter_ != next_builder || edge->ready_.load(std::memory_order_acquire)))
                edge = edge->next_;
            if (!edge) {
                next_ = std::exchange(first_, this);
                registered_ = true;
                return;
            }
            next_builder = edge->builder_;
        }
        throw product_dependency_cycle{};
    }

    ~flight_wait() {
        if (!registered_)
            return;
        std::scoped_lock lock(mutex_);
        auto** edge = &first_;
        while (*edge != this)
            edge = &(*edge)->next_;
        *edge = next_;
    }

    flight_wait(const flight_wait&) = delete;
    flight_wait& operator=(const flight_wait&) = delete;

  private:
    static inline std::mutex mutex_;
    static inline flight_wait* first_ = nullptr;

    std::thread::id waiter_;
    std::thread::id builder_;
    const std::atomic<bool>& ready_;
    flight_wait* next_ = nullptr;
    bool registered_ = false;
};

} // namespace

uint64_t product_cache::product_request::generation(std::span<const block_key> keys) const {
    return topology ? scan(keys, snapshot) : fixed_generation;
}

product_cache::flight::flight(const product_request& request)
    : owner(request.snapshot.owner_), topology(request.topology), source_generation(request.snapshot.generation()) {}

bool product_cache::flight::is_for(const product_request& request) const {
    return topology == request.topology && source_generation == request.snapshot.generation() &&
           same_owner(owner, request.snapshot.owner_);
}

std::shared_ptr<const product_cache::cached_product> product_cache::flight::await() const {
    if (!ready.load(std::memory_order_acquire)) {
        const flight_wait wait(builder, ready);
        ready.wait(false, std::memory_order_acquire);
    }
    if (failure)
        std::rethrow_exception(failure);
    return result;
}

product_cache::input_list product_cache::product_history::find_inputs(const product_request& request) const {
    const auto& owner = request.snapshot.owner_;
    if (latest && latest->stamp->topology == request.topology && same_owner(latest_owner, owner))
        return latest->stamp->inputs;
    for (const auto& row : recorded) {
        if (!same_owner(row.owner, owner))
            continue;
        if (const auto stamp = row.stamp.lock(); stamp && stamp->topology == request.topology)
            return stamp->inputs;
    }
    for (const auto& work : pending) {
        if (work->stamp && work->topology == request.topology && same_owner(work->owner, owner))
            return work->stamp->inputs;
    }
    return {};
}

product_cache::product_access product_cache::find_or_reserve(product_history& history, const product_request& request,
                                                             input_list inputs,
                                                             const std::shared_ptr<flight>& discovery) {
    std::shared_ptr<const cached_product> retired;
    std::shared_ptr<flight> joined;
    auto generation = request.fixed_generation;
    bool needs_validation = request.topology.has_value();
    for (;;) {
        std::unique_lock lock(mutex_);
        if (request.topology) {
            if (!discovery && !joined) {
                const auto existing =
                    std::ranges::find_if(history.pending, [&](const auto& work) { return work->is_for(request); });
                if (existing != history.pending.end())
                    joined = *existing;
            }
            if (auto current = history.find_inputs(request); current && current != inputs) {
                inputs = std::move(current);
                needs_validation = true;
            }
            if (inputs && needs_validation) {
                lock.unlock();
                generation = request.generation(*inputs);
                needs_validation = false;
                continue;
            }
        }

        const auto matches = [&](const product_stamp& candidate) {
            if (candidate.topology != request.topology)
                return false;
            if (request.topology)
                return candidate.generation == generation && candidate.inputs == inputs;
            if (!std::ranges::equal(request.inputs, *candidate.inputs))
                return false;
            if (!inputs)
                inputs = candidate.inputs;
            return candidate.generation == generation;
        };

        std::shared_ptr<const cached_product> hit;
        const auto& owner = request.snapshot.owner_;
        if (history.latest && same_owner(history.latest_owner, owner) && matches(*history.latest->stamp))
            hit = history.latest;

        if (!hit) {
            for (const auto& row : history.recorded) {
                if (!same_owner(row.owner, owner))
                    continue;
                if (const auto stamp = row.stamp.lock(); stamp && matches(*stamp)) {
                    hit = row.product.lock();
                    if (hit)
                        break;
                }
            }
        }

        if (hit) {
            retired = history.promote(request, hit);
            return {std::move(hit), {}, false};
        }
        if (joined)
            return {{}, std::move(joined), false};
        for (const auto& work : history.pending) {
            if (work->stamp && same_owner(work->owner, owner) && matches(*work->stamp))
                return {{}, work, false};
        }
        if (!inputs && !request.topology)
            return {};

        auto work = discovery ? discovery : std::make_shared<flight>(request);
        if (inputs)
            work->stamp = std::make_shared<const product_stamp>(inputs, request.topology, generation);
        if (!discovery)
            history.pending.push_back(work);
        return {{}, std::move(work), true};
    }
}

std::shared_ptr<const product_cache::cached_product>
product_cache::product_history::promote(const product_request& request,
                                        const std::shared_ptr<const cached_product>& product) {
    const auto generation = request.snapshot.generation();
    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && latest_generation > generation)
        return {};

    latest_owner = owner;
    latest_generation = generation;
    return latest == product ? nullptr : std::exchange(latest, product);
}

void product_cache::product_history::record(const product_request& request,
                                            const std::shared_ptr<const cached_product>& product) {
    std::erase_if(recorded, [](const auto& row) { return row.product.expired(); });
    recorded.push_back({request.snapshot.owner_, product->stamp, product});
}

void product_cache::complete(product_history& history, const product_request& request,
                             const std::shared_ptr<flight>& work, bool built) {
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        if (work->result && !work->failure) {
            try {
                if (built)
                    history.record(request, work->result);
                retired = history.promote(request, work->result);
            } catch (...) {
                work->failure = std::current_exception();
            }
        }
        std::erase(history.pending, work);
    }
    work->ready.store(true, std::memory_order_release);
    work->ready.notify_all();
}

void product_cache::retain(product_history& history, const product_request& request,
                           const std::shared_ptr<const cached_product>& product) {
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        retired = history.promote(request, product);
    }
}

bool product_cache::bind_lineage(const version& snapshot) {
    std::scoped_lock lock(mutex_);
    if (same_owner(lineage_, std::weak_ptr<const version::lineage>{}))
        lineage_ = snapshot.owner_;
    return same_owner(lineage_, snapshot.owner_);
}

product_cache::read_scope::read_scope(product_cache& owner, typed_key id)
    : cache(owner), key(id), history(cache.acquire_history(key)) {}

product_cache::read_scope::~read_scope() { cache.release_history(key, history); }

std::shared_ptr<product_cache::product_history> product_cache::acquire_history(const typed_key& key) {
    std::scoped_lock lock(mutex_);
    auto found = products_.find(key);
    if (found == products_.end())
        found = products_.emplace(key, std::make_shared<product_history>()).first;
    ++found->second->readers;
    return found->second;
}

void product_cache::release_history(const typed_key& key, const std::shared_ptr<product_history>& history) {
    std::scoped_lock lock(mutex_);
    if (--history->readers != 0 || history->latest)
        return;
    const auto found = products_.find(key);
    if (found != products_.end() && found->second == history)
        products_.erase(found);
}

void product_cache::detach(const typed_key& key) {
    decltype(products_)::node_type retired;
    {
        std::scoped_lock lock(mutex_);
        retired = products_.extract(key);
    }
}

} // namespace khaoz::worlddata
