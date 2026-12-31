#include "old_block_tally.hpp"
#include "route_query.hpp"

#include <algorithm>
#include <iterator>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

bool old_for(const path_world& current, const block& facts) noexcept {
    const auto* now = current.stored(facts.place());
    return !now || now->facts.get() != &facts;
}

uint64_t storage_of(const block_source& source) noexcept {
    return sizeof(source) + source.relied.capacity() * sizeof(relied_block) +
           source.bodies.capacity() * sizeof(body_identity);
}

} // namespace

uint32_t old_block_tally::held_lists::from(uint64_t generation) const noexcept {
    return first + static_cast<uint32_t>(std::ranges::lower_bound(generations, generation) - generations.begin());
}

old_block_tally::old_block_tally(std::span<const std::weak_ptr<world_hold>> holds, const next_list& next)
    : next_(next) {
    members_.reserve(holds.size());
    if (next_.stream) {
        auto& edited = worlds_[next_.stream];
        edited.newest = next_.list;
        edited.generations.push_back(next_.list->generation() - 1);
    }
    for (const auto& weak : holds)
        add(weak);
    number_lists();
    for (const auto& [stream, lists] : worlds_) {
        add_departed(lists, stream->history_);
        if (stream == next_.stream)
            add_departed(lists, next_.removed);
    }
    find_old_lists();
}

old_block_tally::held_lists& old_block_tally::lists_of(const world_hold& held) {
    auto& lists = worlds_[held.stream_.get()];
    if (!lists.newest) {
        lists.stream = held.stream_;
        lists.current = lists.stream->current();
        lists.newest = lists.current.get();
    }
    return lists;
}

uint32_t old_block_tally::number_of(const std::shared_ptr<const block>& facts) {
    const auto [row, first] = block_numbers_.try_emplace(facts.get(), static_cast<uint32_t>(blocks_.size()));
    if (first) {
        const auto& source = facts->source();
        const auto [number, first_block] = source_numbers_.try_emplace(&source, static_cast<uint32_t>(sources_.size()));
        if (first_block)
            sources_.push_back({storage_of(source)});
        blocks_.push_back({facts, facts->storage_bytes(), number->second});
    }
    return row->second;
}

void old_block_tally::add(const std::weak_ptr<world_hold>& weak) {
    const auto held = weak.lock();
    if (!held)
        return;
    auto& lists = lists_of(*held);
    member row{weak, &lists,      held->order_, 0,   0, static_cast<uint32_t>(held_blocks_.size()),
               0,    held->kind_, false,        true};
    if (held->list_) {
        row.generation = held->list_->generation();
        lists.generations.push_back(row.generation);
    }
    for (const auto& facts : held->blocks_)
        if (old_for(*lists.newest, *facts))
            held_blocks_.push_back(number_of(facts));
    row.end_block = static_cast<uint32_t>(held_blocks_.size());
    row.old = row.first_block != row.end_block;
    members_.push_back(std::move(row));
}

void old_block_tally::number_lists() {
    for (auto& [stream, lists] : worlds_) {
        std::ranges::sort(lists.generations);
        const auto twice = std::ranges::unique(lists.generations);
        lists.generations.erase(twice.begin(), twice.end());
        lists.first = list_count_;
        list_count_ += static_cast<uint32_t>(lists.generations.size());
    }
    for (auto& row : members_)
        if (row.kind == hold_kind::search)
            row.list = row.lists->from(row.generation);
}

void old_block_tally::add_departed(const held_lists& lists, std::span<const block_lifetime> history) {
    for (const auto& lifetime : history) {
        const auto first = lists.from(lifetime.since);
        const auto last = lists.from(lifetime.until);
        if (first == last)
            continue;
        if (const auto facts = lifetime.facts.lock(); facts && old_for(*lists.newest, *facts))
            departed_.push_back({number_of(facts), first, last});
    }
}

void old_block_tally::find_old_lists() {
    std::vector<int32_t> begins(std::size_t{list_count_} + 1);
    for (const auto& row : departed_) {
        ++begins[row.first];
        --begins[row.last];
    }
    int32_t old_blocks = 0;
    for (auto& row : begins)
        row = old_blocks += row;
    for (auto& row : members_)
        if (row.kind == hold_kind::search)
            row.old = begins[row.list] != 0;
}

uint64_t old_block_tally::bytes_of(uint32_t block) noexcept {
    auto& row = blocks_[block];
    if (std::exchange(row.counted, pass_) == pass_)
        return 0;
    ++counted_blocks_;
    auto& source = sources_[row.source];
    return row.bytes + (std::exchange(source.counted, pass_) == pass_ ? 0 : source.bytes);
}

bool old_block_tally::counted(const block& facts) const noexcept {
    const auto number = block_numbers_.find(&facts);
    return number != block_numbers_.end() && blocks_[number->second].counted == pass_;
}

uint64_t old_block_tally::kept_bytes(bool with_current) {
    ++pass_;
    counted_blocks_ = 0;
    uint64_t bytes = 0;
    next_kept_.assign(std::size_t{list_count_} + 1, std::numeric_limits<uint32_t>::max());
    for (const auto& row : members_) {
        if (!row.kept)
            continue;
        if (row.kind == hold_kind::search)
            next_kept_[row.list] = row.list;
        for (auto i = row.first_block; i < row.end_block; ++i)
            bytes += bytes_of(held_blocks_[i]);
    }
    if (with_current) {
        const auto current = worlds_.at(next_.stream).from(next_.list->generation() - 1);
        next_kept_[current] = current;
    }
    for (auto list = list_count_; list-- > 0;)
        next_kept_[list] = std::min(next_kept_[list], next_kept_[list + 1]);
    for (const auto& row : departed_)
        if (next_kept_[row.first] < row.last)
            bytes += bytes_of(row.block);
    return bytes;
}

old_block_counts old_block_tally::count() {
    old_block_counts total;
    for (auto& row : members_) {
        row.kept = !row.hold.expired();
        if (!row.kept || !row.old)
            continue;
        switch (row.kind) {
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
    if (next_.stream)
        bytes_with_current_ = kept_bytes(true);
    total.bytes = bytes_ = kept_bytes(false);
    total.blocks = counted_blocks_;
    return total;
}

void old_block_tally::request_releases(uint64_t limit) {
    std::vector<member*> oldest;
    for (auto& row : members_) {
        const auto held = row.hold.lock();
        row.kept = held && !held->changed();
        if (row.kept && row.old && row.kind != hold_kind::drop)
            oldest.push_back(&row);
    }
    std::ranges::stable_sort(oldest, {}, [](const member* row) { return std::pair(row->kind, row->order); });
    std::size_t released = 0;
    for (auto most = oldest.size(); released < most;) {
        const auto middle = released + (most - released) / 2;
        for (std::size_t i = 0; i < oldest.size(); ++i)
            oldest[i]->kept = i >= middle;
        if (kept_bytes(false) <= limit)
            most = middle;
        else
            released = middle + 1;
    }
    for (const auto* row : std::span(oldest).first(released))
        if (const auto held = row->hold.lock()) {
            held->changed_.store(true, std::memory_order_seq_cst);
            if (const auto search = held->search_.lock())
                search->try_evict_world(*held);
        }
}

bool old_block_tally::fits_with(std::span<const std::shared_ptr<world_hold>> later, uint64_t limit) const {
    const bool holds_current = std::ranges::any_of(
        later, [&](const auto& held) { return held->list_ && held->stream_.get() == next_.stream; });
    // A block or a file that is counted twice here only sends the change round once more.
    auto bytes = holds_current ? bytes_with_current_ : bytes_;
    for (const auto& held : later) {
        const auto current = held->stream_->current();
        const auto& newest = held->stream_.get() == next_.stream ? *next_.list : *current;
        for (const auto& facts : held->blocks_)
            if (old_for(newest, *facts) && !counted(*facts))
                bytes += facts->storage_bytes() + storage_of(facts->source());
    }
    return bytes <= limit;
}

std::vector<block_lifetime> old_block_tally::needed(const path_world_store& stream,
                                                    std::span<const block_lifetime> history) const {
    std::vector<block_lifetime> result;
    const auto& lists = worlds_.at(&stream);
    std::ranges::copy_if(history, std::back_inserter(result), [&](const block_lifetime& lifetime) {
        return !lifetime.facts.expired() && next_kept_[lists.from(lifetime.since)] < lists.from(lifetime.until);
    });
    return result;
}

} // namespace khaoz::worlddata::nav
