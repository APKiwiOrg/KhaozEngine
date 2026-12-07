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

product_cache::family_registration::family_registration(const product_request& request)
    : lineage(request.snapshot.owner_), topology(request.topology),
      explicit_keys(request.inputs.begin(), request.inputs.end()) {}

std::strong_ordering product_cache::family_registration::compare(const product_request& request) const {
    if (lineage.owner_before(request.snapshot.owner_))
        return std::strong_ordering::less;
    if (request.snapshot.owner_.owner_before(lineage))
        return std::strong_ordering::greater;
    const auto order = topology <=> request.topology;
    if (order != 0 || topology)
        return order;
    return std::lexicographical_compare_three_way(explicit_keys.begin(), explicit_keys.end(), request.inputs.begin(),
                                                  request.inputs.end());
}

std::weak_ptr<product_cache::input_family> product_cache::family_registration::current() const {
    std::scoped_lock lock(mutex_);
    return current_;
}

void product_cache::family_registration::set_current(const std::shared_ptr<input_family>& family) {
    std::scoped_lock lock(mutex_);
    current_ = family;
}

std::span<const block_key> product_cache::input_family::keys() const {
    return registration->topology ? discovered : registration->explicit_keys;
}

product_cache::product_ptr product_cache::input_family::find(uint64_t generation) const {
    std::scoped_lock lock(index_mutex_);
    const auto row = index_.find(generation);
    return row == index_.end() ? nullptr : row->second.lock();
}

void product_cache::input_family::record(const product_ptr& result) const {
    std::scoped_lock lock(index_mutex_);
    index_.insert_or_assign(result->identity.generation, result);
}

void product_cache::input_family::forget_expired(uint64_t generation) const {
    std::scoped_lock lock(index_mutex_);
    const auto row = index_.find(generation);
    if (row != index_.end() && row->second.expired())
        index_.erase(row);
}

product_cache::cached_product::~cached_product() { identity.family->forget_expired(identity.generation); }

product_cache::participant::participant(product_cache& owner, typed_key id, const product_request& query)
    : cache(owner), key(id), request(query) {
    std::scoped_lock lock(cache.mutex_);
    auto found = cache.products_.find(key);
    if (found == cache.products_.end())
        found = cache.products_.emplace(key, std::make_shared<product_history>()).first;
    history = found->second;
    older = std::exchange(history->readers, this);
    if (older)
        older->newer = this;
    admission = ++history->admissions;
}

product_cache::participant::~participant() {
    std::unique_lock lock(cache.mutex_);
    selecting = false;
    cache.probes_done_.wait(lock, [&] { return probes == 0; });
    if (newer)
        newer->older = older;
    else
        history->readers = older;
    if (older)
        older->newer = newer;
    if (!history->readers && !history->latest) {
        const auto found = cache.products_.find(key);
        if (found != cache.products_.end() && found->second == history)
            cache.products_.erase(found);
    }
}

std::pair<std::shared_ptr<product_cache::input_family>, bool> product_cache::participant::inputs() {
    std::shared_ptr<input_family> proposed;
    for (;;) {
        std::shared_ptr<const family_table> table;
        {
            std::scoped_lock lock(cache.mutex_);
            table = history->families;
        }
        const auto before = [](const auto& entry, const product_request& query) { return entry->compare(query) < 0; };
        if (table) {
            const auto row = std::lower_bound(table->begin(), table->end(), request, before);
            if (row != table->end() && (*row)->compare(request) == 0) {
                if (auto family = (*row)->current().lock())
                    return {std::move(family), false};
            }
        }
        if (!proposed) {
            auto registration = std::make_shared<family_registration>(request);
            proposed = std::make_shared<input_family>(registration);
            registration->set_current(proposed);
        }
        auto next = std::make_shared<family_table>();
        if (table) {
            next->reserve(table->size() + 1);
            for (const auto& entry : *table) {
                if (!entry->current().expired())
                    next->push_back(entry);
            }
        }
        const auto position = std::lower_bound(next->begin(), next->end(), request, before);
        next->insert(position, proposed->registration);
        std::scoped_lock lock(cache.mutex_);
        if (history->families == table) {
            history->families = std::move(next);
            return {std::move(proposed), request.topology.has_value()};
        }
    }
}

product_cache::product_ptr product_cache::participant::completed(const std::shared_ptr<input_family>& family) {
    std::scoped_lock lock(cache.mutex_);
    const auto& latest = history->latest;
    if (!handoff && latest && latest->identity.family == family &&
        latest->identity.generation <= request.snapshot.generation() &&
        request.snapshot.generation() <= history->latest_generation)
        handoff = latest;
    if (handoff)
        selecting = false;
    return handoff;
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
    if (!handoff)
        handoff = identity.family->find(identity.generation);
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

product_cache::product_ptr product_cache::participant::promote(std::unique_lock<std::mutex>& lock,
                                                               const product_ptr& result) {
    for (;;) {
        const auto& latest = history->latest;
        if (latest && same_owner(latest->identity.family->registration->lineage, request.snapshot.owner_) &&
            history->latest_generation > request.snapshot.generation())
            return {};
        if (!latest || latest == result)
            break;

        const offer displaced{latest->identity, history->latest_generation, latest};
        uint64_t checked = 0;
        do {
            const auto admitted = history->admissions;
            hand_off<product_generation>(lock, displaced, checked);
            checked = admitted;
        } while (same_owner(displaced.value, latest) && checked != history->admissions);
        if (same_owner(displaced.value, latest) && displaced.through == history->latest_generation)
            break;
    }
    history->latest_generation = request.snapshot.generation();
    return history->latest == result ? nullptr : std::exchange(history->latest, result);
}

void product_cache::participant::retain(const product_ptr& result) {
    product_ptr displaced;
    std::unique_lock lock(cache.mutex_);
    displaced = promote(lock, result);
}

bool product_cache::participant::publish(const std::shared_ptr<flight>& work) {
    product_ptr displaced;
    std::unique_lock lock(cache.mutex_);
    if (work->result) {
        try {
            work->identity.family->record(work->result);
        } catch (...) {
            work->failure = std::current_exception();
        }
    }
    std::erase(history->builds, work);
    work->signal();
    if (!work->result || work->failure)
        return false;
    displaced = promote(lock, work->result);
    return true;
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
