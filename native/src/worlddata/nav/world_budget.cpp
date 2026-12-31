#include "path_world_store.hpp"
#include "route_query.hpp"

#include <algorithm>
#include <iterator>
#include <map>
#include <unordered_map>

namespace khaoz::worlddata::nav {
namespace {

bool old_for(const path_world& current, const block& facts) noexcept {
    const auto* now = current.stored(facts.place());
    return !now || now->facts.get() != &facts;
}

std::size_t storage_of(const block_source& source) noexcept {
    return sizeof(source) + source.relied.capacity() * sizeof(relied_block) +
           source.bodies.capacity() * sizeof(body_identity);
}

} // namespace

class world_budget::tally {
    struct source_charge {
        uint64_t bytes;
        std::size_t projected{}, live{};
    };

    struct block_charge {
        std::shared_ptr<const block> facts;
        source_charge* source;
        uint64_t bytes;
        std::size_t projected{}, live{};
    };

    struct cohort {
        std::vector<block_charge*> older;
        std::size_t projected{};
        bool live{};
    };

    struct member {
        std::weak_ptr<world_hold> holder;
        std::size_t cohort_index;
        hold_kind kind;
        uint64_t order;
    };

    struct stream_lists {
        std::shared_ptr<const path_world_store> stream;
        std::shared_ptr<const path_world> current;
        std::map<uint64_t, std::size_t> versions;
    };

  public:
    tally(const world_budget& budget, const path_world_store* edited, const path_world* next,
          std::span<const block_lifetime> removed) {
        members_.reserve(budget.holds_.size());
        for (const auto& weak : budget.holds_) {
            const auto held = weak.lock();
            if (!held)
                continue;
            auto& lists = streams_[held->stream_.get()];
            if (!lists.stream) {
                lists.stream = held->stream_;
                lists.current = lists.stream->current();
            }
            const bool editing = held->stream_.get() == edited;
            const auto& newest = editing ? *next : *lists.current;
            std::size_t index = cohorts_.size();
            if (held->list_) {
                if (held->list_.get() == &newest || (lists.stream->history_.empty() && (!editing || removed.empty())))
                    continue;
                const auto [version, first] = lists.versions.try_emplace(held->list_->generation(), index);
                if (first)
                    cohorts_.emplace_back();
                index = version->second;
            } else {
                cohorts_.emplace_back();
                for (const auto& facts : held->blocks_)
                    if (old_for(newest, *facts))
                        cohorts_.back().older.push_back(&charge(facts));
                if (cohorts_.back().older.empty()) {
                    cohorts_.pop_back();
                    continue;
                }
            }
            members_.push_back({weak, index, held->kind_, held->order_});
            if (!held->changed())
                ++cohorts_[index].projected;
        }

        for (const auto& [identity, lists] : streams_) {
            if (lists.versions.empty())
                continue;
            const bool editing = identity == edited;
            const auto& newest = editing ? *next : *lists.current;
            add_history(lists, newest, lists.stream->history_);
            if (editing)
                add_history(lists, newest, removed);
        }
    }

    [[nodiscard]] old_block_counts live(uint64_t waiting_changes) {
        old_block_counts total;
        total.waiting_changes = waiting_changes;
        for (auto& [identity, row] : blocks_)
            row.live = 0;
        for (auto& [identity, row] : sources_)
            row.live = 0;
        for (auto& row : cohorts_)
            row.live = false;
        for (const auto& entry : members_) {
            auto& group = cohorts_[entry.cohort_index];
            if (entry.holder.expired())
                continue;
            group.live = true;
            if (group.older.empty())
                continue;
            switch (entry.kind) {
            case hold_kind::reader:
                ++total.readers;
                break;
            case hold_kind::search:
                ++total.searches;
                break;
            case hold_kind::route:
                ++total.routes;
                break;
            case hold_kind::drop:
                ++total.drops;
                break;
            }
        }
        for (const auto& row : cohorts_)
            if (row.live)
                for (auto* charged : row.older)
                    if (charged->live++ == 0) {
                        ++total.blocks;
                        total.bytes += charged->bytes;
                        if (charged->source->live++ == 0)
                            total.bytes += charged->source->bytes;
                    }
        return total;
    }

    void request_releases(uint64_t limit) {
        uint64_t projected = 0;
        for (const auto& row : cohorts_)
            if (row.projected != 0)
                for (auto* charged : row.older)
                    if (charged->projected++ == 0) {
                        projected += charged->bytes;
                        if (charged->source->projected++ == 0)
                            projected += charged->source->bytes;
                    }
        if (projected <= limit)
            return;
        if (!std::ranges::is_sorted(members_, {}, &member::order))
            std::ranges::sort(members_, {}, &member::order);
        for (const auto kind : {hold_kind::search, hold_kind::route})
            for (const auto& entry : members_) {
                if (projected <= limit)
                    return;
                if (entry.kind != kind)
                    continue;
                auto& group = cohorts_[entry.cohort_index];
                if (group.older.empty())
                    continue;
                const auto held = entry.holder.lock();
                if (!held || held->changed())
                    continue;
                held->changed_.store(true, std::memory_order_seq_cst);
                if (kind == hold_kind::search)
                    if (const auto search = held->search_.lock())
                        search->try_evict_world(*held);
                if (--group.projected == 0)
                    for (auto* charged : group.older)
                        if (--charged->projected == 0) {
                            projected -= charged->bytes;
                            if (--charged->source->projected == 0)
                                projected -= charged->source->bytes;
                        }
            }
    }

    void keep_history(path_world_store& stream, std::span<const block_lifetime> removed) const {
        const auto list = streams_.find(&stream);
        if (list == streams_.end()) {
            stream.history_.clear();
            return;
        }
        const auto& versions = list->second.versions;
        const auto needed = [&](const block_lifetime& interval) {
            if (interval.facts.expired())
                return false;
            for (auto it = versions.lower_bound(interval.since); it != versions.end() && it->first < interval.until; ++it)
                if (cohorts_[it->second].live)
                    return true;
            return false;
        };
        stream.history_.reserve(stream.history_.size() + removed.size());
        std::erase_if(stream.history_, [&](const block_lifetime& interval) { return !needed(interval); });
        std::ranges::copy_if(removed, std::back_inserter(stream.history_), needed);
    }

  private:
    [[nodiscard]] block_charge& charge(const std::shared_ptr<const block>& facts) {
        if (const auto found = blocks_.find(facts.get()); found != blocks_.end())
            return found->second;
        const auto& source = facts->source();
        const auto row = sources_.try_emplace(&source, source_charge{storage_of(source)}).first;
        return blocks_.emplace(facts.get(), block_charge{facts, &row->second, facts->storage_bytes()}).first->second;
    }

    void add_history(const stream_lists& lists, const path_world& newest, std::span<const block_lifetime> history) {
        for (const auto& interval : history) {
            const auto first = lists.versions.lower_bound(interval.since);
            if (first == lists.versions.end() || first->first >= interval.until)
                continue;
            const auto facts = interval.facts.lock();
            if (!facts || !old_for(newest, *facts))
                continue;
            auto& charged = charge(facts);
            for (auto it = first; it != lists.versions.end() && it->first < interval.until; ++it)
                cohorts_[it->second].older.push_back(&charged);
        }
    }

    std::unordered_map<const path_world_store*, stream_lists> streams_;
    std::unordered_map<const block*, block_charge> blocks_;
    std::unordered_map<const block_source*, source_charge> sources_;
    std::vector<cohort> cohorts_;
    std::vector<member> members_;
};

old_block_counts world_budget::counts() {
    const block_retirement_scope defer(*retirement_);
    const std::scoped_lock lock(mutex_);
    std::erase_if(holds_, [](const auto& held) { return held.expired(); });
    auto counts = tally(*this, nullptr, nullptr, {}).live(waiting_changes_);
    counts.deferred_bytes = retirement_->bytes();
    return counts;
}

bool world_budget::admit(path_world_store& stream, const path_world& next, std::span<const block_lifetime> removed) {
    const block_retirement_scope defer(*retirement_);
    std::erase_if(holds_, [](const auto& held) { return held.expired(); });
    if (holds_.empty()) {
        stream.history_.clear();
        return true;
    }
    for (const auto& weak : holds_)
        if (const auto held = weak.lock(); held && held->kind_ == hold_kind::search && held->changed())
            if (const auto search = held->search_.lock())
                search->try_evict_world(*held);

    tally accounting(*this, &stream, &next, removed);
    if (accounting.live(waiting_changes_).bytes > limit_) {
        accounting.request_releases(limit_);
        if (accounting.live(waiting_changes_).bytes > limit_) {
            ++waiting_changes_;
            return false;
        }
    }
    accounting.keep_history(stream, removed);
    return true;
}

} // namespace khaoz::worlddata::nav
