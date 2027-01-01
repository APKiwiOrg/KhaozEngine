#include "descent_record.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

descent_record::descent_record(const descent_facts& facts, const descent_names& names, const descent_way& way,
                               direction source)
    : facts_(facts), names_(names), way_(way), source_(source) {
    for (const auto& use : facts_.uses_of(way_)) {
        const auto& face = facts_.faces[use.face];
        owners_.push_back(face.owner);
        owners_.push_back(face.installed_owner);
        points_ += static_cast<uint32_t>(descent_facts::stored_corners(face, names_.drifted));
    }
    std::ranges::sort(owners_);
    const auto twice = std::ranges::unique(owners_);
    owners_.erase(twice.begin(), twice.end());
    for (const auto owner : owners_)
        name_bytes_ += static_cast<uint32_t>(names_.owners[owner].world.size() + names_.owners[owner].local.size());
}

void descent_record::describe(khaoz_nav_descent_rows& rows) const noexcept {
    rows.faces_needed = way_.use_count;
    rows.points_needed = points_;
    rows.owners_needed = static_cast<uint32_t>(owners_.size());
    rows.names_needed = name_bytes_;
    rows.fringe_needed = static_cast<uint32_t>(way_.fringe_bytes());
    rows.way = {source_.x + way_.x, source_.z + way_.z, way_.width, way_.height};
    rows.drifted = static_cast<uint32_t>(names_.drifted);
}

bool descent_record::fits(const khaoz_nav_descent_rows& rows) const noexcept {
    return rows.face_capacity >= way_.use_count && rows.point_capacity >= points_ &&
           rows.owner_capacity >= owners_.size() && rows.name_capacity >= name_bytes_ &&
           rows.fringe_capacity >= way_.fringe_bytes();
}

uint32_t descent_record::number_of(uint16_t owner) const noexcept {
    return static_cast<uint32_t>(std::ranges::lower_bound(owners_, owner) - owners_.begin());
}

khaoz_nav_descent_face descent_record::row_of(const face_use& use) const noexcept {
    const auto& face = facts_.faces[use.face];
    khaoz_nav_descent_face row{};
    row.address = face.address;
    row.part = face.part;
    row.leaf = face.leaf;
    row.feature = face.feature;
    row.drift = face.drift;
    row.point_count = face.corners;
    row.owner = number_of(face.owner);
    row.installed_owner = number_of(face.installed_owner);
    row.kind = face.kind;
    row.ground = static_cast<uint8_t>(face.ground);
    row.sets = use.sets;
    if (face.corners == 0) {
        const auto& round = facts_.rounds[face.first];
        row.position = round.position;
        std::ranges::copy(round.rotation, row.rotation);
        row.radius = round.radius;
        row.half_length = round.half_length;
    }
    return row;
}

void descent_record::write(const khaoz_nav_descent_rows& rows) const noexcept {
    auto* row = rows.faces;
    uint32_t points = 0;
    for (const auto& use : facts_.uses_of(way_)) {
        *row = row_of(use);
        row->first_point = points;
        ++row;
        const auto& face = facts_.faces[use.face];
        const auto corners = descent_facts::stored_corners(face, names_.drifted);
        for (const auto corner : std::span(facts_.corners).subspan(corners == 0 ? 0 : face.first, corners))
            rows.points[points++] = facts_.points[corner];
    }
    auto* letter = rows.names;
    for (std::size_t i = 0; i < owners_.size(); ++i) {
        const auto& [world, local] = names_.owners[owners_[i]];
        rows.owners[i] = {static_cast<uint32_t>(world.size()), static_cast<uint32_t>(local.size())};
        for (const auto* name : {&world, &local})
            letter = std::ranges::transform(*name, letter, [](char from) { return static_cast<uint8_t>(from); }).out;
    }
    std::ranges::copy(facts_.fringe_of(way_), rows.fringe);
}

} // namespace khaoz::worlddata::nav
