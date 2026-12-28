#include "verified_assets.hpp"

namespace khaoz::worlddata::map {
namespace {

template <typename Index> auto find(const Index& index, std::string_view id) noexcept {
    const auto at = index.find(id);
    return at == index.end() || !at->second ? nullptr : &at->second->data();
}

} // namespace

const prefab_asset* verified_assets::find_prefab(std::string_view id) const noexcept { return find(prefabs_, id); }

const support_payload* verified_assets::find_support(std::string_view id) const noexcept { return find(supports_, id); }

const prefab_light* verified_assets::find_light(std::string_view id) const noexcept { return find(lights_, id); }

} // namespace khaoz::worlddata::map
