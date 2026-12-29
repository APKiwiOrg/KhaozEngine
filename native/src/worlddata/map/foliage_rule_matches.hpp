#pragma once

#include "member_name.hpp"

#include <set>
#include <string_view>

namespace khaoz::worlddata::map {

struct foliage_tag_less {
    bool operator()(std::string_view left, std::string_view right) const { return member_name_before(left, right); }
};

template <typename Rules, typename Tags, typename Visit>
void visit_foliage_rules(const Rules& rules, std::string_view asset, const Tags& authored_tags, Visit visit) {
    const auto group = rules.find(asset);
    if (group == rules.end())
        return;
    std::set<std::string_view, foliage_tag_less> tags(authored_tags.begin(), authored_tags.end());
    tags.insert("");
    for (const auto tag : tags)
        if (const auto match = group->second.find(tag); match != group->second.end())
            visit(match->second);
}

} // namespace khaoz::worlddata::map
