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

void product_cache::completion::await() const {
    if (!ready.load(std::memory_order_acquire)) {
        const flight_wait waiting(owner, ready);
        ready.wait(false, std::memory_order_acquire);
    }
    if (failure)
        std::rethrow_exception(failure);
}

void product_cache::completion::signal() {
    ready.store(true, std::memory_order_release);
    ready.notify_all();
}

product_cache::family::family(std::shared_ptr<directory> listing, const product_request& request)
    : home(std::move(listing)), lineage(request.snapshot.owner_), topology(request.topology),
      keys(request.inputs.begin(), request.inputs.end()) {
    ready.store(!topology, std::memory_order_relaxed);
}

product_cache::family::~family() {
    const std::scoped_lock lock(home->mutex);
    home->families.erase(slot);
}

uint64_t product_cache::family::digest(const product_request& request) {
    const auto mix = [](uint64_t hash, uint64_t value) {
        return hash ^ (value + 0x9e3779b97f4a7c15ULL + (hash << 6U) + (hash >> 2U));
    };
    if (request.topology)
        return mix(1, *request.topology);
    uint64_t hash = 0;
    for (const auto& input : request.inputs) {
        hash = mix(hash, uint64_t{input.area} << 16U | uint64_t{input.kind});
        hash = mix(hash, uint64_t{static_cast<uint32_t>(input.x)} << 32U | uint64_t{static_cast<uint32_t>(input.z)});
        hash = mix(hash, input.index);
    }
    return hash;
}

bool product_cache::family::matches(const product_request& request) const {
    return same_owner(lineage, request.snapshot.owner_) && topology == request.topology &&
           (topology || std::ranges::equal(keys, request.inputs));
}

void product_cache::family::forget(uint64_t generation) {
    const std::scoped_lock lock(home->mutex);
    const auto found = rows.find(generation);
    if (found != rows.end() && found->second.done.expired() && !found->second.pending)
        rows.erase(found);
}

product_cache::record::~record() { source->forget(generation); }

product_cache::grace::~grace() {
    // Unlink successors only this node owns, so releasing a long chain does not recurse once per node.
    for (auto rest = std::move(next); rest && rest.use_count() == 1;) {
        auto following = std::move(rest->next);
        rest = std::move(following);
    }
}

product_cache::reader::reader(product_cache& owner, typed_key id, const product_request& query)
    : cache(owner), key(id), request(query) {
    const std::scoped_lock lock(cache.mutex_);
    auto found = cache.products_.find(key);
    if (found == cache.products_.end())
        found = cache.products_.emplace(key, std::make_shared<shelf>()).first;
    history = found->second;
    ++history->readers;
    pins = history->pins;
    candidate = history->latest;
    through = history->latest_generation;
}

product_cache::reader::~reader() {
    product_ptr displaced;
    const std::scoped_lock lock(cache.mutex_);
    const auto generation = request.snapshot.generation();
    const auto& latest = history->latest;
    const bool newer_retained = latest && same_owner(latest->source->lineage, request.snapshot.owner_) &&
                                history->latest_generation > generation;
    if (settled && !history->retired && !newer_retained) {
        history->latest_generation = generation;
        if (latest != settled)
            displaced = std::exchange(history->latest, settled);
    }
    if (--history->readers == 0 && !history->latest) {
        const auto found = cache.products_.find(key);
        if (found != cache.products_.end() && found->second == history)
            cache.products_.erase(found);
    }
}

bool product_cache::reader::newest() {
    if (candidate && (candidate->generation > request.snapshot.generation() || !candidate->source->matches(request)))
        candidate.reset();
    if (candidate && request.snapshot.generation() <= through)
        settled = std::move(candidate);
    return static_cast<bool>(settled);
}

std::pair<std::shared_ptr<product_cache::family>, bool> product_cache::reader::identify() {
    if (candidate)
        return {candidate->source, false};

    const auto hash = family::digest(request);
    auto& listing = *history->index;
    std::shared_ptr<family> existing;
    std::shared_ptr<family> spare;
    for (uint64_t examined = 0;;) {
        existing.reset();
        {
            const std::scoped_lock lock(listing.mutex);
            auto entry = listing.families.upper_bound({hash, examined});
            for (; entry != listing.families.end() && entry->first.first == hash; ++entry) {
                existing = entry->second.lock();
                if (existing)
                    break;
            }
            if (existing) {
                examined = entry->first.second;
            } else if (spare) {
                spare->slot = {hash, ++listing.serials};
                listing.families.emplace(spare->slot, spare);
                return {std::move(spare), request.topology.has_value()};
            }
        }
        if (existing && existing->matches(request))
            return {std::move(existing), false};
        if (!existing)
            spare = std::make_shared<family>(history->index, request);
    }
}

void product_cache::reader::abandon(const family& source) {
    const std::scoped_lock lock(source.home->mutex);
    source.home->families.erase(source.slot);
}

std::pair<std::shared_ptr<product_cache::flight>, bool> product_cache::reader::reserve(family& source,
                                                                                       uint64_t generation) {
    const std::scoped_lock lock(source.home->mutex);
    if (const auto found = source.rows.find(generation); found != source.rows.end()) {
        settled = found->second.done.lock();
        if (settled)
            return {};
        if (found->second.pending)
            return {found->second.pending, false};
    }
    auto work = std::make_shared<flight>();
    source.rows[generation].pending = work;
    return {std::move(work), true};
}

void product_cache::reader::publish(family& source, uint64_t generation, const std::shared_ptr<flight>& work,
                                    std::shared_ptr<grace> next) {
    std::shared_ptr<grace> filled;
    {
        const std::scoped_lock lock(cache.mutex_);
        const std::scoped_lock index_lock(source.home->mutex);
        const auto found = source.rows.find(generation);
        found->second.pending.reset();
        if (work->result) {
            found->second.done = work->result;
            filled = std::exchange(history->pins, std::move(next));
            filled->kept = work->result;
            filled->next = history->pins;
        } else {
            source.rows.erase(found);
        }
    }
    work->signal();
}

bool product_cache::bind_lineage(const version& snapshot) {
    std::scoped_lock lock(mutex_);
    if (same_owner(lineage_, std::weak_ptr<const version::lineage>{}))
        lineage_ = snapshot.owner_;
    return same_owner(lineage_, snapshot.owner_);
}

void product_cache::detach(const typed_key& key) {
    std::shared_ptr<shelf> detached;
    product_ptr released;
    const std::scoped_lock lock(mutex_);
    const auto found = products_.find(key);
    if (found == products_.end())
        return;
    detached = std::move(found->second);
    products_.erase(found);
    detached->retired = true;
    released = std::move(detached->latest);
}

} // namespace khaoz::worlddata
