#pragma once

#include "folder_budget.hpp"
#include "folder_links.hpp"

#include <functional>
#include <string_view>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

class map_root;

/// Gives every name in the rows that no walk visits: transfers, attachments, transforms, roofs, storeys, floors and
/// plants. It knows no types and finds a name by the shape of its member, so it also sees a member that is new.
void visit_text_names(const fp::FpScope& scope, const map_root& root, folder_budget& budget,
                      const std::function<void(link_name holder, link_name target)>& visit);

} // namespace khaoz::worlddata::map
