#include "link_order.hpp"

#include <cmath>
#include <tuple>

namespace khaoz::worlddata::nav {
namespace {

float target_height(const map& owner, const khaoz_nav_link& link) noexcept {
    const float height = owner.cell({link.to_layer, link.to_x, link.to_z}).surface;
    return std::isnan(height) ? -std::numeric_limits<float>::infinity() : height;
}

auto facts(const map& owner, const khaoz_nav_link& link) noexcept {
    return std::tuple(link.kind, link.to_z, link.to_x, target_height(owner, link), link.cost, link.terrain, link.areas);
}

} // namespace

bool precedes(const map& owner, const khaoz_nav_link& first, const khaoz_nav_link& second) noexcept {
    return facts(owner, first) < facts(owner, second);
}

} // namespace khaoz::worlddata::nav
