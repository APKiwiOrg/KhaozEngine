#pragma once

#include "effective_children.hpp"

namespace khaoz::worlddata::map {

struct prefab_remap_storage;

void check_effective_attachments(const map_root& root, const effective_authored_rows& authored);
[[nodiscard]] prefab_surface effective_prefab_surface(const root_surface& surface, bool copy_tags = true);
[[nodiscard]] std::string take_prefab_digest(std::variant<std::string, refusal> digest);

} // namespace khaoz::worlddata::map
