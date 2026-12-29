#include "water_body.hpp"

#include "paint_clip.hpp"
#include "patch_write.hpp"
#include "refusal_error.hpp"
#include "space_geometry.hpp"
#include "water_diagnostics.hpp"
#include "water_hash.hpp"
#include "water_write.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <set>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

void write_optional_text(form_writer& out, std::optional<std::string_view> value) {
    if (value)
        out.text(*value);
    else
        out.null();
}

void write_pose(form_writer& out, const effective_transform& transform) {
    out.object({
        {"x", [&] { out.number(transform.x); }},
        {"y", [&] { out.number(transform.y); }},
        {"z", [&] { out.number(transform.z); }},
        {"yawRadians", [&] { out.number(transform.yaw_radians); }},
        {"scale", [&] { out.number(transform.scale); }},
    });
}

void write_pose(form_writer& out, const std::optional<space_pose>& pose) {
    if (const auto resolved = pose_for(pose); resolved)
        write_pose(out, resolved->transform());
    else
        out.null();
}

void write_frame(form_writer& out, const ground_frame& frame) {
    using namespace water_wire;
    object(out, unit_field(out, "cellUnitMetres", frame.lattice.cell_unit_metres),
           unit_field(out, "heightUnitMetres", frame.lattice.height_unit_metres),
           write_scalar(out, "rowDirection",
                        std::string_view(frame.lattice.rows == row_direction::positive_z ? "PositiveZ" : "NegativeZ")),
           write_scalar(out, "datum", std::string_view("WorldY0")));
}

void describe_surface(form_writer& out, const effective_surface& surface, bool with_pose) {
    static constexpr std::array<std::string_view, 3> roles{"SupportFloor", "Ceiling", "PaintOverride"};
    static constexpr std::array<std::string_view, 2> policies{"Native", "LegacyTileWorld"};
    std::vector<form_writer::member> parts{
        {"id", [&] { out.text(surface.ground.id); }},
        {"frame", [&] { write_frame(out, surface.ground.frame); }},
        {"role", [&] { out.text(roles[surface.ground.role]); }},
        {"presencePolicy", [&] { out.text(policies[surface.ground.policy]); }},
    };
    if (with_pose)
        parts.push_back({"pose", [&] { write_pose(out, surface.pose); }});
    out.object(std::move(parts));
}

std::set<std::string_view, ordinal_less> relation_surfaces(const topology_record& record) {
    std::set<std::string_view, ordinal_less> ids;
    if (const auto* chain = std::get_if<boundary_chain>(&record.value)) {
        for (const auto& vertex : chain->vertices)
            ids.insert(vertex.vertex.surface_id);
        if (const auto& patch = chain->source_patch; patch)
            ids.insert(patch->surface_id);
    } else if (const auto* opening = std::get_if<horizontal_opening>(&record.value)) {
        ids.insert(opening->patch.surface_id);
    } else if (const auto* portal = std::get_if<cave_portal>(&record.value)) {
        for (const auto& vertex : portal->interval)
            ids.insert(vertex.surface_id);
    }
    return ids;
}

std::string relation_digest(const fp::FpScope& scope, const map_effective_view& view, record_ref reference,
                            const topology_record& record) {
    const auto encoded = json::writer::write({}, [&](auto& json) {
        patch_wire::writer writer(json);
        patch_wire::write_record(writer, record);
    });
    const auto* witness = view.record_witness(reference.id);
    const auto ids = relation_surfaces(record);
    return hash_water(scope, "kemap/water-relation/1", [&](auto& out) {
        out.object({{"record", [&] { out.encoded(encoded); }},
                    {"pose", [&] { write_pose(out, witness ? witness->pose : std::nullopt); }},
                    {"frames", [&] {
                         out.array([&] {
                             for (const auto id : ids) {
                                 const auto* surface = view.surface(id);
                                 if (surface == nullptr)
                                     reject(refusal(refusal_reason::reference_missing).surface_id(id));
                                 describe_surface(out, *surface, true);
                             }
                         });
                     }}});
    });
}

std::string boundary_digest(const map_effective_view& view, std::string_view owner, std::string_view role) {
    auto calculated = occupied_boundary(view, owner, role);
    if (const auto* problem = std::get_if<membership_cold_failure>(&calculated)) {
        require_memory(*problem);
        if (const auto& detail = problem->reason(); detail)
            reject(detail->detail);
        throw paint::precision_error{};
    }
    return std::move(std::get<std::string>(calculated));
}

std::string fragment_id(const water_occupied_part& piece) {
    return occupied_fragment(
        {piece.space, {}, {}, {}, piece.lower.identity, piece.upper.identity, piece.path, piece.parent, false});
}

void write_fragments(form_writer& out, const map_effective_view& view, const water_body_geometry& result) {
    struct fragment {
        const water_occupied_part* piece;
        std::string id;
        std::size_t rank;
    };
    std::vector<fragment> parts;
    if (result.occupied) {
        std::set<std::string_view, ordinal_less> covered;
        for (const auto& cover : result.body->covers)
            covered.insert(cover.id);
        for (const auto& part : result.occupied->parts)
            if (covered.contains(part.space))
                parts.push_back({&part, fragment_id(part), parts.size()});
    }
    auto& memory = *std::pmr::new_delete_resource();
    paint::arithmetic math(memory);
    std::ranges::sort(parts, [&](const auto& a, const auto& b) {
        if (const auto order = ordinal_compare(a.id, b.id); order != 0)
            return order < 0;
        const auto order = math.compare(a.piece->polygon.front(), b.piece->polygon.front());
        return order == 0 ? a.rank < b.rank : order < 0;
    });
    out.array([&] {
        for (const auto& row : parts) {
            const auto& part = *row.piece;
            out.array([&] {
                out.text(row.id);
                for (const auto* bound : std::array{&part.lower, &part.upper}) {
                    out.text(bound->identity.owner);
                    out.text(bound->identity.role);
                    out.text(bound->identity.digest);
                }
                for (std::size_t i = 0; i + 4 < part.path.size(); i += 5) {
                    out.text(boundary_digest(view, part.path[i], "ancestor-space"));
                    out.text(boundary_digest(view, part.path[i + 1], part.path[i + 2]));
                    out.text(boundary_digest(view, part.path[i + 3], part.path[i + 4]));
                }
                for (const auto& point : part.polygon) {
                    out.text(water_rational_text(point.x));
                    out.text(water_rational_text(point.z));
                    for (const auto* bound : std::array{&part.lower, &part.upper}) {
                        if (const auto& height = bound->height; height) {
                            if (const auto* plane = std::get_if<exact_value>(&*height))
                                out.text(water_rational_text(*plane));
                            else {
                                water_exact_storage scratch(memory);
                                out.text(water_rational_text(
                                    water_wide_height(scratch, std::get<surface_triangle>(*height), point)));
                            }
                        } else {
                            out.null();
                        }
                    }
                }
            });
        }
    });
}

void write_regions(form_writer& out, const water_region_geometry& regions, exact_value exact_level) {
    out.array([&] {
        for (const auto& region : regions.regions) {
            std::vector<form_writer::member> values{
                {"space", [&] { out.text(region.space); }},
                {"kind", [&] { out.text(water_region_kind_name(region.kind)); }},
            };
            if (region.fragment)
                values.push_back({"fragment", [&] { out.text(region.fragment->id); }});
            values.push_back({"triangles", [&] {
                                  out.array([&] {
                                      if (!region.semantic.empty())
                                          for (const auto& polygon : region.semantic)
                                              for (const auto& point : polygon) {
                                                  out.text(water_rational_text(point.x));
                                                  out.text(water_rational_text(exact_level));
                                                  out.text(water_rational_text(point.z));
                                              }
                                      else
                                          for (const auto& triangle : region.triangles)
                                              for (const auto& point : triangle) {
                                                  out.text(water_rational_text(point.x));
                                                  out.text(water_rational_text(point.y));
                                                  out.text(water_rational_text(point.z));
                                              }
                                  });
                              }});
            out.object(std::move(values));
        }
    });
}

} // namespace

std::string water_body_manifest(const fp::FpScope& scope, const water_body& body) {
    return hash_water(scope, "kemap/water-body-doc/1", [&](auto& out) { write_water_body(out, body); });
}

std::string water_medium_manifest(const fp::FpScope& scope, const water_medium& medium) {
    return hash_water(scope, "kemap/water-medium/1", [&](auto& out) { write_water_medium(out, medium); });
}

std::string water_effective_manifest(const fp::FpScope& scope, const water_body& body,
                                     const effective_transform& transform) {
    return hash_water(scope, "kemap/effective-water/1", [&](auto& out) {
        out.object({
            {"definition", [&] { out.text(water_body_manifest(scope, body)); }},
            {"pose", [&] { write_pose(out, transform); }},
            {"queryPolicy", [&] { out.integer(2); }},
        });
    });
}

std::string water_compilation_digest(const fp::FpScope& scope, const map_effective_view& view,
                                     const water_body_geometry& result, std::string_view transform,
                                     exact_value exact_level) {
    std::vector<const space_patch_read*> patches;
    std::set<std::string_view, ordinal_less> surfaces(result.regions.surfaces.begin(), result.regions.surfaces.end());
    for (const auto patch : result.regions.patches)
        if (const auto* read = view.read(patch); read != nullptr && read->status == surface_patch_status::present) {
            patches.push_back(read);
            surfaces.insert(patch.surface_id);
        }
    return hash_water(scope, "kemap/water-body/1", [&](auto& out) {
        std::vector<form_writer::member> values{
            {"body", [&] { out.text(water_body_manifest(scope, *result.body)); }},
            {"medium",
             [&] {
                 if (result.medium != nullptr)
                     out.text(water_medium_manifest(scope, *result.medium));
                 else
                     out.null();
             }},
        };
        if (result.uses_occupied) {
            values.push_back({"transform", [&] { out.text(transform); }});
            values.push_back({"occupiedPolicy", [&] { out.integer(2); }});
            values.push_back({"deepestExact", [&] {
                                  if (const auto& deepest = result.regions.deepest; deepest)
                                      out.text(water_rational_text(*deepest));
                                  else
                                      out.null();
                              }});
            values.push_back({"relations", [&] {
                                  out.array([&] {
                                      for (const auto reference : result.relation_reads) {
                                          const auto found = view.record(reference);
                                          if (found.record != nullptr)
                                              out.text(relation_digest(scope, view, reference, *found.record));
                                      }
                                  });
                              }});
            values.push_back({"fragments", [&] { write_fragments(out, view, result); }});
        }
        values.push_back({"surfaces", [&] {
                              out.array([&] {
                                  for (const auto surface : surfaces)
                                      if (const auto* found = view.surface(surface))
                                          describe_surface(out, *found, false);
                              });
                          }});
        values.push_back({"patches", [&] {
                              out.array([&] {
                                  for (const auto* patch : patches)
                                      out.array([&] {
                                          out.text(water_patch_name(patch->key));
                                          out.text(patch->digest);
                                      });
                              });
                          }});
        values.push_back({"status", [&] { out.text(water_body_status_name(result.status)); }});
        values.push_back({"detail", [&] {
                              write_optional_text(out, result.detail.empty()
                                                           ? std::nullopt
                                                           : std::optional<std::string_view>(result.detail));
                          }});
        values.push_back({"deepestBedBits", [&] {
                              if (const auto& deepest = result.deepest; deepest)
                                  out.integer(std::bit_cast<std::int32_t>(*deepest == 0.F ? 0.F : *deepest));
                              else
                                  out.null();
                          }});
        values.push_back(
            {"bounds", [&] {
                 if (const auto& box = result.bounds; box)
                     out.array([&] {
                         for (auto value : {box->min_x, box->min_y, box->min_z, box->max_x, box->max_y, box->max_z})
                             out.text(std::to_string(std::bit_cast<std::int64_t>(value == 0. ? 0. : value)));
                     });
                 else
                     out.null();
             }});
        values.push_back({"regions", [&] { write_regions(out, result.regions, exact_level); }});
        values.push_back({"closedContours", [&] {
                              out.array([&] {
                                  for (const auto& contour : result.regions.closed_contours)
                                      out.array([&] {
                                          out.text(contour.space);
                                          if (contour.fragment)
                                              out.text(*contour.fragment);
                                          out.text(water_rational_text(contour.from.x));
                                          out.text(water_rational_text(contour.from.z));
                                          out.text(water_rational_text(contour.to.x));
                                          out.text(water_rational_text(contour.to.z));
                                      });
                              });
                          }});
        out.object(std::move(values));
    });
}

} // namespace khaoz::worlddata::map
