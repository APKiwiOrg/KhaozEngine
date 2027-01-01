#pragma once

#include "canonical_text.hpp"
#include "normal_form.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

/// The rows that the digests of a map folder take of its things. Each writes one value.
void write_placement_shape(form_writer& out, std::string_view placement);
void write_water_shape(form_writer& out, std::string_view body);
/// A record without its material, which only a strip has.
void write_record_shape(form_writer& out, std::string_view record);
void write_instance_shape(form_writer& out, const canonical_object& instance);
void write_pose_row(form_writer& out, const canonical_object& transform);
void write_attachment_row(form_writer& out, const canonical_object& attachment);
/// Surface, slot, window, presence, heights, facts, corner owners and edges of a patch.
void write_ground_row(form_writer& out, const canonical_object& patch);
/// Surface, slot, window, presence and the cells without height and walking flags. On a floor that paints another one
/// a hidden cell has no paint, so its flag stays.
void write_paint_row(form_writer& out, const canonical_object& patch, bool paints);
void write_patch_key(form_writer& out, const canonical_object& patch);
/// A child of a building as a path file sees it. False for a light, a marker and a roof, which write nothing.
bool write_child_shape(form_writer& out, std::string_view child);

} // namespace khaoz::worlddata::map
