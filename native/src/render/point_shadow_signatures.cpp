#include "point_shadow_signatures.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <ranges>
#include <utility>

namespace khaoz::render {
namespace {

constexpr std::size_t lookahead = 4;
constexpr std::size_t change_limit = 32;

template <std::size_t Size>
bool same_bits(const std::array<float, Size>& left, const std::array<float, Size>& right) noexcept {
    using words = std::array<uint32_t, Size>;
    return std::bit_cast<words>(left) == std::bit_cast<words>(right);
}

bool same_sphere(mesh_shadow_bounds a, mesh_shadow_bounds b) noexcept {
    return std::bit_cast<uint32_t>(a.radius) == std::bit_cast<uint32_t>(b.radius) && same_bits(a.center, b.center);
}

bool same_box(const point_shadow_box& a, const point_shadow_box& b) noexcept {
    return same_bits(a.minimum, b.minimum) && same_bits(a.maximum, b.maximum);
}

struct rigid_entry {
    uint64_t mesh_key;
    const rigid_shadow_source& source;
    mesh_shadow_bounds sphere;

    [[nodiscard]] bool matches(const rigid_entry& other) const noexcept {
        const auto& a = source;
        const auto& b = other.source;
        return mesh_key == other.mesh_key && a.kind == b.kind && a.complement == b.complement && a.cut == b.cut &&
               a.anchored == b.anchored && (!a.anchored || a.anchor == b.anchor) &&
               std::bit_cast<uint32_t>(a.dissolve) == std::bit_cast<uint32_t>(b.dissolve) &&
               same_sphere(sphere, other.sphere) && same_bits(a.transform, b.transform);
    }
};

auto still_rigid(std::span<const point_rigid_caster> rigid, std::span<const mesh_shadow_bounds> bounds) {
    return std::views::iota(std::size_t{0}, rigid.size()) |
           std::views::filter([rigid](std::size_t i) { return !rigid[i].source.moving; }) |
           std::views::transform(
               [rigid, bounds](std::size_t i) { return rigid_entry{rigid[i].mesh_key, rigid[i].source, bounds[i]}; });
}

template <typename Iterator> struct ordered_diff {
    Iterator old;
    Iterator old_end;
    Iterator current;
    Iterator current_end;
    std::vector<mesh_shadow_bounds>& changed;

    bool note(Iterator& first) {
        if (changed.size() == change_limit)
            return false;
        changed.push_back((*first).sphere);
        ++first;
        return true;
    }

    bool note_run(Iterator& first, Iterator end) {
        const auto key = (*first).mesh_key;
        do {
            if (!note(first))
                return false;
        } while (first != end && (*first).mesh_key == key);
        return true;
    }

    [[nodiscard]] std::pair<Iterator, Iterator> find_match() {
        auto a = old;
        auto b = current;
        for (std::size_t step = 0; step < lookahead; ++step) {
            if (a != old_end)
                ++a;
            if (b != current_end)
                ++b;
            if (a != old_end && (*a).matches(*current))
                return {a, current};
            if (b != current_end && (*old).matches(*b))
                return {old, b};
            if (a != old_end && b != current_end && (*a).matches(*b))
                return {a, b};
        }
        return {old, current};
    }

    bool collect() {
        while (old != old_end && current != current_end) {
            if ((*old).matches(*current)) {
                ++old;
                ++current;
                continue;
            }
            const auto [a, b] = find_match();
            if (a == old && b == current) {
                if (!note_run(old, old_end) || !note_run(current, current_end))
                    return false;
                continue;
            }
            while (old != a) {
                if (!note(old))
                    return false;
            }
            while (current != b) {
                if (!note(current))
                    return false;
            }
        }
        while (old != old_end)
            if (!note(old))
                return false;
        while (current != current_end)
            if (!note(current))
                return false;
        return true;
    }
};

} // namespace

bool point_shadow_signatures::plant::matches(const plant& other) const noexcept {
    return mesh_key == other.mesh_key && anchor == other.anchor && same_sphere(sphere, other.sphere) &&
           same_bits(transform, other.transform);
}

point_shadow_signatures::lamp_shape::lamp_shape(const point_shadow_request& request) noexcept
    : absolute(request.absolute) {
    const auto& light = request.source->light;
    if ((light.flags & KHAOZ_RENDER_POINT_LIGHT_ANCHORED) != 0) {
        anchor = {light.anchor_x, light.anchor_y, light.anchor_z};
        local_center = xyz(std::span{light.position_radius}.first<3>());
        local_exclusion = {xyz(light.exclusion_min), xyz(light.exclusion_max)};
    }
}

bool point_shadow_signatures::lamp_shape::matches(const lamp_shape& other) const noexcept {
    return anchor == other.anchor && same_bits(local_center, other.local_center) &&
           same_box(local_exclusion, other.local_exclusion) && same_bits(absolute.center, other.absolute.center) &&
           std::bit_cast<uint32_t>(absolute.radius) == std::bit_cast<uint32_t>(other.absolute.radius) &&
           std::bit_cast<uint32_t>(absolute.near_radius) == std::bit_cast<uint32_t>(other.absolute.near_radius) &&
           same_box(absolute.exclusion, other.absolute.exclusion);
}

void point_shadow_signatures::begin(std::vector<point_rigid_caster>& rigid, point_caster_index& index) {
    std::erase_if(lamps_, [&](const auto& entry) { return entry.second.frame != frame_; });
    ++frame_;
    // The same spheres can be in reach under one rounding and out of it under another.
    const auto controls = fp::FpScope::arithmetic_controls();
    if (controls != arithmetic_controls_)
        lamps_.clear();
    arithmetic_controls_ = controls;
    previous_rigid_.swap(rigid);
    rigid.clear();
    index.recycle_bounds(previous_bounds_);
    previous_plants_.swap(plants_);
    plants_.clear();
    changed_.clear();
}

void point_shadow_signatures::compare(std::span<const point_rigid_caster> rigid, const point_caster_index& index,
                                      const point_shadow_foliage& foliage) {
    for (auto i = static_cast<uint32_t>(rigid.size()); i < index.size(); ++i) {
        const auto source = foliage.at(i);
        plants_.push_back({source.mesh, source.transform,
                           source.anchor == nullptr ? std::nullopt : std::optional{*source.anchor}, index.bounds()[i]});
    }
    all_changed_ = true;
    if (lamps_.empty())
        return;
    auto before = still_rigid(previous_rigid_, previous_bounds_);
    auto after = still_rigid(rigid, index.bounds());
    all_changed_ =
        !ordered_diff{before.begin(), before.end(), after.begin(), after.end(), changed_}.collect() ||
        !ordered_diff{previous_plants_.begin(), previous_plants_.end(), plants_.begin(), plants_.end(), changed_}
             .collect();
}

std::optional<uint64_t> point_shadow_signatures::reuse(const point_shadow_request& request, uint64_t interior_version) {
    if (all_changed_ || !request.is_static() || request.key == 0)
        return std::nullopt;
    const auto previous = lamps_.find(request.key);
    if (previous == lamps_.end())
        return std::nullopt;
    auto& lamp = previous->second;
    if (lamp.frame != frame_ - 1 || lamp.interior_version != interior_version ||
        !lamp.shape.matches(lamp_shape{request}) || std::ranges::any_of(changed_, [&](const auto& sphere) {
            return touches_point_shell(sphere, request.absolute);
        }))
        return std::nullopt;
    lamp.frame = frame_;
    return lamp.signature;
}

void point_shadow_signatures::remember(const point_shadow_request& request, uint64_t interior_version) {
    if (request.is_static() && request.key != 0)
        lamps_.insert_or_assign(request.key, lamp{lamp_shape{request}, interior_version, request.signature, frame_});
}

} // namespace khaoz::render
