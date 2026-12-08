#include "change_set.hpp"

#include "version.hpp"

#include <stdexcept>

namespace khaoz::worlddata {

std::vector<change_entry> diff(const version& from, const version& to) {
    if (from.owner_ != to.owner_)
        throw std::invalid_argument("World data versions belong to different documents");
    if (from.generation() == to.generation())
        return {};

    std::vector<change_entry> changes;
    auto before = from.states_.begin();
    auto after = to.states_.begin();
    while (before != from.states_.end() || after != to.states_.end()) {
        const auto* left = before == from.states_.end() ? nullptr : &*before;
        const auto* right = after == to.states_.end() ? nullptr : &*after;
        if (left && right && left->entry.key != right->entry.key) {
            if (left->entry.key < right->entry.key)
                right = nullptr;
            else
                left = nullptr;
        }
        if (left)
            ++before;
        if (right)
            ++after;

        const auto* old_block = left ? left->entry.value : nullptr;
        const auto* new_block = right ? right->entry.value : nullptr;
        if (old_block == new_block)
            continue;
        const auto& latest = !left || (right && left->entry.generation < right->entry.generation) ? *right : *left;
        const auto kind = !old_block ? change_kind::added : !new_block ? change_kind::removed : change_kind::changed;
        changes.push_back({latest.entry.key, kind, latest.cause, latest.entry.generation});
    }
    return changes;
}

} // namespace khaoz::worlddata
