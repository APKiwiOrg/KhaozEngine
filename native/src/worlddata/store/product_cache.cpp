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

product_cache::flight_chain::~flight_chain() {
    while (first)
        take(first);
}

void product_cache::flight_chain::push(std::shared_ptr<flight> work) {
    work->next = std::move(first);
    first = std::move(work);
}

void product_cache::flight_chain::remove(const std::shared_ptr<flight>& work) {
    auto* link = &first;
    while (*link != work)
        link = &(*link)->next;
    take(*link);
}

std::shared_ptr<product_cache::flight> product_cache::flight_chain::take(std::shared_ptr<flight>& link) {
    auto work = std::move(link);
    link = std::move(work->next);
    return work;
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
    for (auto* work = flights.first.get(); work; work = work->next.get()) {
        if (work->stamp && work->topology == request.topology && same_owner(work->owner, owner))
            return work->stamp->inputs;
    }
    for (auto* read = validating; read; read = read->older) {
        if (read->request.topology == request.topology && same_owner(read->request.snapshot.owner_, owner))
            return read->inputs;
    }
    return {};
}

product_cache::validation_scope::validation_scope(product_cache& owner, product_history& row,
                                                  const product_request& query,
                                                  const std::shared_ptr<flight>& discovering)
    : cache(owner), history(row), request(query), discovery(discovering) {}

product_cache::validation_scope::~validation_scope() {
    if (inputs)
        cache.end_validation(*this);
}

product_cache::validation_scope* product_cache::validation_scope::using_inputs(validation_scope* first,
                                                                               const input_list& keys) {
    while (first && first->inputs != keys)
        first = first->older;
    return first;
}

product_cache::product_access product_cache::begin_lazy(validation_scope& validation, input_list loaded_inputs) {
    std::scoped_lock lock(mutex_);
    auto& history = validation.history;
    const auto& request = validation.request;
    if (!validation.discovery) {
        for (auto* link = &history.flights.first; *link; link = &(*link)->next) {
            const auto& work = *link;
            if (!work->handoff && work->is_for(request)) {
                validation.joined = work;
                break;
            }
        }
    }

    validation.inputs = history.find_inputs(request);
    if (!validation.inputs)
        validation.inputs = std::move(loaded_inputs);
    if (validation.inputs) {
        validation.older = std::exchange(history.validating, &validation);
        if (validation.older)
            validation.older->newer = &validation;
        return {};
    }
    if (validation.joined)
        return {{}, validation.joined, false};

    auto work = std::make_shared<flight>(request);
    history.flights.push(work);
    return {{}, std::move(work), true};
}

product_cache::product_access product_cache::resolve(validation_scope& validation, product_stamp stamp) {
    flight_chain handoffs;
    std::shared_ptr<const cached_product> retired;
    std::scoped_lock lock(mutex_);
    auto access = validation.history.resolve(validation, std::move(stamp), retired);
    if (validation.inputs)
        validation.unlink(handoffs);
    return access;
}

product_cache::product_access product_cache::product_history::resolve(const validation_scope& validation,
                                                                      product_stamp stamp,
                                                                      std::shared_ptr<const cached_product>& retired) {
    std::shared_ptr<const cached_product> hit;
    const auto& request = validation.request;
    const auto matches = [&](const product_stamp& candidate) {
        if (candidate.topology != request.topology)
            return false;
        if (request.topology)
            return candidate.generation == stamp.generation && candidate.inputs == stamp.inputs;
        if (!std::ranges::equal(request.inputs, *candidate.inputs))
            return false;
        if (!stamp.inputs)
            stamp.inputs = candidate.inputs;
        return candidate.generation == stamp.generation;
    };

    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && matches(*latest->stamp))
        hit = latest;

    if (!hit) {
        for (const auto& row : recorded) {
            if (!same_owner(row.owner, owner))
                continue;
            if (const auto candidate = row.stamp.lock(); candidate && matches(*candidate)) {
                hit = row.product.lock();
                if (hit)
                    break;
            }
        }
    }

    if (hit) {
        retired = promote(request, hit);
        return {std::move(hit), {}, false};
    }
    if (validation.joined)
        return {{}, validation.joined, false};
    for (auto* link = &flights.first; *link; link = &(*link)->next) {
        const auto& work = *link;
        if (!work->handoff && work->stamp && same_owner(work->owner, owner) && matches(*work->stamp))
            return {{}, work, false};
    }
    if (!stamp.inputs)
        return {};

    auto work = validation.discovery ? validation.discovery : std::make_shared<flight>(request);
    work->stamp = std::make_shared<const product_stamp>(std::move(stamp));
    if (!validation.discovery)
        flights.push(work);
    return {{}, std::move(work), true};
}

void product_cache::validation_scope::unlink(flight_chain& retired) {
    if (newer)
        newer->older = older;
    else
        history.validating = older;
    if (older)
        older->newer = newer;

    if (history.flights.first) {
        const auto previous = using_inputs(older, inputs);
        for (auto* link = &history.flights.first; *link;) {
            auto& work = **link;
            if (work.handoff == this) {
                // Moving the boundary toward older readers keeps later scans from extending the handoff.
                work.handoff = previous;
                if (!previous) {
                    retired.push(flight_chain::take(*link));
                    continue;
                }
            }
            link = &work.next;
        }
    }
    inputs.reset();
}

void product_cache::end_validation(validation_scope& validation) {
    flight_chain retired;
    {
        std::scoped_lock lock(mutex_);
        validation.unlink(retired);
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
                work->handoff = validation_scope::using_inputs(history.validating, work->result->stamp->inputs);
            } catch (...) {
                work->failure = std::current_exception();
            }
        }
        if (!work->handoff)
            history.flights.remove(work);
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
