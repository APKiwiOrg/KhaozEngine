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

product_cache::input_family::input_family(const product_request& request)
    : lineage(request.snapshot.owner_), topology(request.topology) {
    if (!topology) {
        keys.assign(request.inputs.begin(), request.inputs.end());
        signal();
    }
}

bool product_cache::input_family::matches(const product_request& request) const {
    return topology == request.topology && same_owner(lineage, request.snapshot.owner_) &&
           (topology || std::ranges::equal(keys, request.inputs));
}

product_cache::record::record(const product_ptr& result)
    : family(result->identity.family), lineage(result->identity.family->lineage),
      topology(result->identity.family->topology), key_count(result->identity.family->keys.size()),
      generation(result->identity.generation), product(result) {}

bool product_cache::record::possible(const product_request& request) const {
    return topology == request.topology && same_owner(lineage, request.snapshot.owner_) &&
           generation <= request.snapshot.generation() && (topology || key_count == request.inputs.size());
}

product_cache::catalog::catalog(const std::shared_ptr<const catalog>& previous, const product_ptr& result) {
    if (previous) {
        rows.reserve(previous->rows.size() + 1);
        for (const auto& row : previous->rows) {
            if (!row->product.expired())
                rows.push_back(row);
        }
    }
    auto added = std::make_shared<record>(result);
    // For each input list, only the greatest stamp at or below the requested snapshot could match.
    const auto precedes = [](const auto& lhs, const auto& rhs) {
        return same_owner(lhs->family, rhs->family) ? lhs->generation > rhs->generation
                                                    : lhs->family.owner_before(rhs->family);
    };
    const auto position = std::ranges::lower_bound(rows, added, precedes);
    rows.insert(position, std::move(added));
}

bool product_cache::cached_product::matches_generation(const version& snapshot) const {
    // Within a lineage the greatest input stamp stays unchanged from that stamp to the build snapshot.
    return identity.generation <= snapshot.generation() &&
           (snapshot.generation() <= built_from ||
            product_generation(identity.family->keys, snapshot) == identity.generation);
}

product_cache::participant::participant(product_cache& owner, typed_key id, const product_request& query)
    : cache(owner), key(id), request(query) {
    std::shared_ptr<const catalog> at_entry;
    {
        std::scoped_lock lock(cache.mutex_);
        auto found = cache.products_.find(key);
        if (found == cache.products_.end())
            found = cache.products_.emplace(key, std::make_shared<product_history>()).first;
        history = found->second;
        older = std::exchange(history->readers, this);
        at_entry = history->recorded;
        if (at_entry) {
            at_entry->candidates(request, [](record& row) {
                if (row.inspectors++ == 0)
                    row.inspecting = row.product.lock();
            });
        }
    }

    if (!at_entry)
        return;
    product_ptr candidate;
    at_entry->candidates(request, [&](record& row) {
        if (row.inspecting && !candidate && row.inspecting->identity.family->matches(request))
            candidate = row.inspecting;
        product_ptr released;
        std::scoped_lock lock(cache.mutex_);
        if (--row.inspectors == 0)
            released = std::move(row.inspecting);
    });
    if (candidate && candidate->matches_generation(request.snapshot)) {
        std::scoped_lock lock(cache.mutex_);
        if (!handoff)
            handoff = std::move(candidate);
    }
}

product_cache::participant::~participant() {
    std::unique_lock lock(cache.mutex_);
    selecting = false;
    cache.probes_done_.wait(lock, [&] { return probes == 0; });
    auto** link = &history->readers;
    while (*link != this)
        link = &(*link)->older;
    *link = older;
    if (!history->readers && !history->latest) {
        const auto found = cache.products_.find(key);
        if (found != cache.products_.end() && found->second == history)
            cache.products_.erase(found);
    }
}

std::pair<std::shared_ptr<product_cache::input_family>, bool> product_cache::participant::inputs() {
    std::shared_ptr<input_family> proposed;
    uint64_t examined = 0;
    for (;;) {
        std::shared_ptr<input_family> family;
        {
            std::scoped_lock lock(cache.mutex_);
            auto row = history->families.upper_bound(examined);
            while (row != history->families.end() && !(family = row->second.lock()))
                row = history->families.erase(row);
            if (family) {
                examined = row->first;
            } else if (proposed) {
                history->families.emplace(++history->next_family, proposed);
                return {proposed, request.topology.has_value()};
            }
        }
        if (family) {
            if (family->matches(request))
                return {std::move(family), false};
        } else {
            proposed = std::make_shared<input_family>(request);
        }
    }
}

void product_cache::participant::abandon(const std::shared_ptr<input_family>& family) {
    std::scoped_lock lock(cache.mutex_);
    std::erase_if(history->families, [&](const auto& row) { return same_owner(row.second, family); });
}

product_cache::product_ptr product_cache::participant::take_hit() {
    std::scoped_lock lock(cache.mutex_);
    if (handoff)
        selecting = false;
    return handoff;
}

std::pair<std::shared_ptr<product_cache::flight>, bool> product_cache::participant::resolve(stamp identity) {
    std::scoped_lock lock(cache.mutex_);
    selecting = false;
    if (!handoff && history->recorded) {
        for (const auto& row : history->recorded->rows) {
            if (row->generation == identity.generation && same_owner(row->family, identity.family)) {
                handoff = row->product.lock();
                if (handoff)
                    break;
            }
        }
    }
    if (handoff)
        return {};
    for (const auto& work : history->builds) {
        if (work->identity == identity)
            return {work, false};
    }
    auto work = std::make_shared<flight>(std::move(identity));
    history->builds.push_back(work);
    return {std::move(work), true};
}

product_cache::product_ptr product_cache::product_history::promote(const version& snapshot,
                                                                   const product_ptr& product) {
    if (latest && same_owner(latest->identity.family->lineage, snapshot.owner_) &&
        latest_generation > snapshot.generation())
        return {};
    latest_generation = snapshot.generation();
    return latest == product ? nullptr : std::exchange(latest, product);
}

void product_cache::participant::retain(const product_ptr& result) {
    product_ptr retired;
    std::scoped_lock lock(cache.mutex_);
    retired = history->promote(request.snapshot, result);
}

void product_cache::participant::publish(const std::shared_ptr<flight>& work) {
    std::shared_ptr<const catalog> previous;
    product_ptr displaced;
    std::unique_lock lock(cache.mutex_);
    if (work->result) {
        try {
            auto rows = std::make_shared<catalog>(history->recorded, work->result);
            previous = std::exchange(history->recorded, std::move(rows));
            displaced = history->promote(request.snapshot, work->result);
        } catch (...) {
            work->failure = std::current_exception();
        }
    }
    std::erase(history->builds, work);
    work->signal();
    if (!work->result || work->failure)
        return;

    for (auto* peer = history->readers; peer; peer = peer->older) {
        if (!peer->selecting || peer->handoff)
            continue;
        ++peer->probes;
        lock.unlock();
        const bool match = work->identity.generation <= peer->request.snapshot.generation() &&
                           work->identity.family->matches(peer->request) &&
                           work->result->matches_generation(peer->request.snapshot);
        lock.lock();
        if (match && peer->selecting && !peer->handoff)
            peer->handoff = work->result;
        if (--peer->probes == 0)
            cache.probes_done_.notify_all();
    }
}

bool product_cache::bind_lineage(const version& snapshot) {
    std::scoped_lock lock(mutex_);
    if (same_owner(lineage_, std::weak_ptr<const version::lineage>{}))
        lineage_ = snapshot.owner_;
    return same_owner(lineage_, snapshot.owner_);
}

void product_cache::detach(const typed_key& key) {
    decltype(products_)::node_type retired;
    {
        std::scoped_lock lock(mutex_);
        retired = products_.extract(key);
    }
}

} // namespace khaoz::worlddata
