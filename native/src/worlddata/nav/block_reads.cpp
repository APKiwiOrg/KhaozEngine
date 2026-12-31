#include "block_reads.hpp"

#include <bit>
#include <span>

namespace khaoz::worlddata::nav {

void block_reads::begin(uint32_t limit, bool closed) {
    limit_ = limit == 0 ? default_block_limit : limit;
    entries_.resize(limit_);
    used_ = 0;
    table_.resize(std::bit_ceil(std::size_t{limit_} * 2));
    last_ = nullptr;
    close_missing_ = closed;
    used_closed_ = limited_ = false;
}

bool block_reads::record(block_place place, const block* facts) noexcept {
    const auto mask = table_.size() - 1;
    auto slot =
        (static_cast<std::size_t>(place.x) * 0x9e3779b1u ^ static_cast<std::size_t>(place.z) * 0x85ebca77u) & mask;
    for (;;) {
        const auto index = table_[slot];
        if (index >= used_ || entries_[index].slot != slot)
            break;
        auto& row = entries_[index];
        if (row.place == place) {
            row.facts = facts;
            row.closed |= !facts && close_missing_;
            last_ = facts;
            used_closed_ |= row.closed;
            return true;
        }
        slot = (slot + 1) & mask;
    }
    if (used_ == limit_) {
        limited_ = true;
        return false;
    }
    table_[slot] = used_;
    const bool closed = !facts && close_missing_;
    entries_[used_++] = {place, facts, slot, closed};
    last_ = facts;
    used_closed_ |= closed;
    return true;
}

bool block_reads::compatible(const path_world& next) const noexcept {
    for (const auto& row : std::span(entries_).first(used_)) {
        if (!row.facts && !row.closed)
            continue;
        const auto* found = next.find(row.place);
        if (row.closed ? found != nullptr : !found || row.facts->source().hash != found->facts->source().hash)
            return false;
    }
    return true;
}

void block_reads::take_list(const path_world& next, bool closed) noexcept {
    close_missing_ |= closed;
    last_ = nullptr;
    for (auto& row : std::span(entries_).first(used_))
        if (row.facts)
            row.facts = next.find(row.place)->facts.get();
}

std::size_t block_reads::storage_bytes() const noexcept {
    return entries_.capacity() * sizeof(entry) + table_.capacity() * sizeof(std::size_t);
}

} // namespace khaoz::worlddata::nav
