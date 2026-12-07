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

std::strong_ordering product_cache::signature::compare(const signature& other) const noexcept {
    if (lineage.owner_before(other.lineage))
        return std::strong_ordering::less;
    if (other.lineage.owner_before(lineage))
        return std::strong_ordering::greater;
    const auto order = topology <=> other.topology;
    return order != 0 ? order : digest <=> other.digest;
}

product_cache::family::family(std::shared_ptr<directory> listing, signature id, std::span<const block_key> inputs)
    : home(std::move(listing)), who(std::move(id)), keys(inputs.begin(), inputs.end()) {
    ready.store(!who.topology, std::memory_order_relaxed);
}

product_cache::family::~family() {
    const std::scoped_lock lock(home->mutex);
    const auto found = home->families.find(who);
    if (found != home->families.end() && found->second.expired())
        home->families.erase(found);
}

uint64_t product_cache::family::digest(const product_request& request) {
    const auto mix = [](uint64_t hash, uint64_t value) {
        return hash ^ (value + 0x9e3779b97f4a7c15ULL + (hash << 6U) + (hash >> 2U));
    };
    uint64_t hash = 0;
    for (const auto& input : request.inputs) {
        hash = mix(hash, uint64_t{input.area} << 16U | uint64_t{input.kind});
        hash = mix(hash, uint64_t{static_cast<uint32_t>(input.x)} << 32U | uint64_t{static_cast<uint32_t>(input.z)});
        hash = mix(hash, input.index);
    }
    return hash;
}

void product_cache::family::forget(uint64_t generation) {
    const std::scoped_lock lock(home->mutex);
    const auto found = rows.find(generation);
    if (found != rows.end() && found->second.done.expired() && !found->second.pending)
        rows.erase(found);
}

product_cache::record::~record() { source->forget(generation); }

product_cache::reader::reader(product_cache& owner, typed_key id, const product_request& query, uint64_t hash)
    : cache(owner), key(id), request(query), who{query.snapshot.owner_, query.topology, hash},
      limit(query.snapshot.generation()) {
    {
        const std::scoped_lock lock(cache.mutex_);
        auto found = cache.products_.find(key);
        if (found == cache.products_.end())
            found = cache.products_.emplace(key, std::make_shared<shelf>()).first;
        history = found->second;
        ++history->readers;
    }
    const std::scoped_lock lock(history->index->mutex);
    const auto& latest = history->latest;
    if (latest && wants(*latest)) {
        source = latest->source;
        if (limit <= history->latest_generation) {
            candidate = latest;
            return;
        }
        slot = latest;
    }
    older = std::exchange(history->validators, this);
    if (older)
        older->newer = this;
    listed = true;
}

product_cache::reader::~reader() {
    product_ptr displaced;
    {
        const std::scoped_lock lock(history->index->mutex);
        delist();
        const auto& latest = history->latest;
        const bool newer_retained =
            latest && same_owner(latest->source->who.lineage, who.lineage) && history->latest_generation > limit;
        if (settled && !history->retired && !newer_retained) {
            history->latest_generation = limit;
            if (latest != settled)
                displaced = std::exchange(history->latest, settled);
        }
    }
    const std::scoped_lock lock(cache.mutex_);
    history->published = history->published || settled;
    if (--history->readers == 0 && !history->published) {
        const auto found = cache.products_.find(key);
        if (found != cache.products_.end() && found->second == history)
            cache.products_.erase(found);
    }
}

bool product_cache::reader::wants(const record& result) const {
    return result.generation <= limit && result.source->who.compare(who) == 0 &&
           (!slot || slot->generation < result.generation);
}

void product_cache::reader::delist() {
    if (!listed)
        return;
    (newer ? newer->older : history->validators) = older;
    if (older)
        older->newer = newer;
    listed = false;
}

bool product_cache::reader::identify() {
    bool inserted = false;
    if (!source) {
        auto& listing = *history->index;
        std::shared_ptr<family> spare;
        while (!source) {
            {
                const std::scoped_lock lock(listing.mutex);
                const auto found = listing.families.find(who);
                if (found != listing.families.end())
                    source = found->second.lock();
                if (!source && spare) {
                    listing.families.insert_or_assign(who, spare);
                    source = std::move(spare);
                    inserted = true;
                }
            }
            if (!source)
                spare = std::make_shared<family>(history->index, who, request.inputs);
        }
    }
    if (!inserted && !request.topology && !std::ranges::equal(source->keys, request.inputs))
        source.reset();
    return inserted && request.topology;
}

void product_cache::reader::abandon() {
    const std::scoped_lock lock(source->home->mutex);
    const auto found = source->home->families.find(who);
    if (found != source->home->families.end() && same_owner(found->second, source))
        source->home->families.erase(found);
}

bool product_cache::reader::newest() {
    settled = std::move(candidate);
    return static_cast<bool>(settled);
}

std::pair<std::shared_ptr<product_cache::flight>, bool> product_cache::reader::reserve(uint64_t generation) {
    const std::scoped_lock lock(history->index->mutex);
    delist();
    if (const auto found = source->rows.find(generation); found != source->rows.end()) {
        settled = found->second.done.lock();
        if (settled)
            return {};
        if (found->second.pending)
            return {found->second.pending, false};
    }
    auto work = std::make_shared<flight>();
    source->rows[generation].pending = work;
    return {std::move(work), true};
}

void product_cache::reader::publish(uint64_t generation, const std::shared_ptr<flight>& work) {
    const auto& result = work->result;
    product_ptr displaced;
    bool recorded = false;
    for (bool unoffered = true; unoffered;) {
        unoffered = false;
        {
            const std::scoped_lock lock(history->index->mutex);
            if (!recorded) {
                const auto found = source->rows.find(generation);
                found->second.pending.reset();
                if (result)
                    found->second.done = result;
                else
                    source->rows.erase(found);
                recorded = true;
            }
            for (auto* peer = result ? history->validators : nullptr; peer; peer = peer->older) {
                if (!peer->wants(*result))
                    continue;
                if (!peer->slot)
                    peer->slot = result;
                else if (!displaced)
                    displaced = std::exchange(peer->slot, result);
                else
                    unoffered = true;
            }
        }
        displaced.reset();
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
    {
        const std::scoped_lock lock(mutex_);
        const auto found = products_.find(key);
        if (found == products_.end())
            return;
        detached = std::move(found->second);
        products_.erase(found);
    }
    const std::scoped_lock lock(detached->index->mutex);
    detached->retired = true;
    released = std::move(detached->latest);
}

} // namespace khaoz::worlddata
