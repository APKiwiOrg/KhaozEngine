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
    auto before = from.states_.root_cursor();
    auto after = to.states_.root_cursor();
    using state = version::block_state;
    const auto emit = [&](const state* left, const state* right) {
        const auto* old_block = left ? left->entry.value : nullptr;
        const auto* new_block = right ? right->entry.value : nullptr;
        if (old_block == new_block)
            return;
        const auto& latest = !left || (right && left->entry.generation < right->entry.generation) ? *right : *left;
        const auto kind = !old_block ? change_kind::added : !new_block ? change_kind::removed : change_kind::changed;
        changes.push_back({latest.entry.key, kind, latest.cause, latest.entry.generation});
    };
    while (!before.empty() || !after.empty()) {
        if (before.shared_with(after)) {
            before.skip();
            after.skip();
            continue;
        }
        const bool left_first = !before.empty() && (after.empty() || before.first() <= after.first());
        const bool right_first = !after.empty() && (before.empty() || after.first() <= before.first());
        if (left_first && !before.page() && (!right_first || after.page() || before.last() >= after.last())) {
            before.descend();
            continue;
        }
        if (right_first && !after.page()) {
            after.descend();
            continue;
        }
        emit(left_first ? &before.row() : nullptr, right_first ? &after.row() : nullptr);
        if (left_first)
            before.advance();
        if (right_first)
            after.advance();
    }
    return changes;
}

} // namespace khaoz::worlddata
