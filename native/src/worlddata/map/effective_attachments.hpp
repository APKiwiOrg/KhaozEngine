#pragma once

#include "effective_children.hpp"

namespace khaoz::worlddata::map {

void check_effective_attachments(const map_root& root, const effective_authored_rows& authored);
[[nodiscard]] prefab_surface effective_prefab_surface(const root_surface& surface, bool copy_tags = true);
/// The pin that an attachment and the transform of its child keep for the captured child where it stands.
[[nodiscard]] std::string captured_descriptor_digest(prefab_child descriptor, const effective_transform& pose);
[[nodiscard]] std::string captured_record_digest(const topology_record& record, patch_key_view anchor,
                                                 const effective_transform& pose);
[[nodiscard]] std::string take_prefab_digest(std::variant<std::string, refusal> digest);

} // namespace khaoz::worlddata::map
