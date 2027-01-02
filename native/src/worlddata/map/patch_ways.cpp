#include "patch_ways.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool patch_ways::changes_order::operator()(const patch_changes& a, const patch_changes& b) const noexcept {
    return a.first != b.first ? a.first < b.first : key_compare(a.second, b.second) < 0;
}

void patch_ways::lead(patch_key_view from, patch_key_view to, std::int64_t changes) {
    if (key_compare(from, to) != 0 && ways_[from].insert({changes, to}).second)
        reach(to, at(from) + changes);
}

void patch_ways::reach(patch_key_view key, std::int64_t changes) {
    const auto [known, added] = changes_.try_emplace(key, changes);
    if (!added)
        known->second = std::min(known->second, changes);
}

std::size_t patch_ways::shorten() {
    std::size_t taken = 0;
    std::set<patch_changes, changes_order> open;
    for (const auto& [key, changes] : changes_)
        open.insert({changes, key});
    while (!open.empty()) {
        const auto [changes, from] = *open.begin();
        open.erase(open.begin());
        const auto ways = ways_.find(from);
        if (ways == ways_.end())
            continue;
        for (const auto& [more, to] : ways->second) {
            ++taken;
            auto& known = changes_.at(to);
            if (known <= changes + more)
                continue;
            open.erase({known, to});
            known = changes + more;
            open.insert({known, to});
        }
    }
    return taken;
}

} // namespace khaoz::worlddata::map
