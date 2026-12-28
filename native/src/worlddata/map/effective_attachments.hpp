#pragma once

#include "effective_children.hpp"

namespace khaoz::worlddata::map {

struct prefab_remap_storage;

void check_effective_attachments(const map_root& root, std::span<const prefab_attachment_transfer> attachments,
                                 std::span<const standalone_transform> poses,
                                 const std::optional<effective_authored_geometry>& geometry);
[[nodiscard]] prefab_surface effective_prefab_surface(const root_surface& surface);
[[nodiscard]] std::string take_prefab_digest(std::variant<std::string, refusal> digest);

} // namespace khaoz::worlddata::map
