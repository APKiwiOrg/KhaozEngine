#include "folder_check_facts.hpp"

#include "effective_attachments.hpp"
#include "map_expansion.hpp"
#include "prefab_digest.hpp"

#include <algorithm>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::check {
namespace {

void add_pose(fact_values& values, const effective_transform& pose) {
    values.add(pose.x).add(pose.y).add(pose.z).add(pose.yaw_radians).add(pose.scale);
}

void add_vector(fact_values& values, const prefab_vector& vector) { values.add(vector.x).add(vector.y).add(vector.z); }

/// Adds values whose order says nothing. Format 9 keeps the order of the file for them, and a save sorts them.
template <typename Rows, typename Describe>
void add_unordered(fact_values& values, const Rows& rows, const Describe& describe) {
    std::vector<short_digest> digests;
    digests.reserve(rows.size());
    for (const auto& row : rows)
        digests.push_back(describe(row).digest());
    std::ranges::sort(digests);
    values.add(digests.size());
    for (const auto& digest : digests)
        values.add(digest);
}

template <typename Rows> void add_texts(fact_values& values, const Rows& rows) {
    add_unordered(values, rows, [](std::string_view row) { return fact_values{}.add(row); });
}

void add_point(fact_values& values, const exact_point& point, const fp::FpScope& scope) {
    values.add(point.x.to_double(scope)).add(point.y.to_double(scope)).add(point.z.to_double(scope));
}

void add_face(fact_values& values, const std::optional<support_face_key>& face) {
    values.add(face.has_value());
    if (face)
        values.add(face->owner)
            .add(face->patch)
            .add(face->cell)
            .add(face->parent)
            .add(face->child)
            .add(static_cast<std::uint8_t>(face->side));
}

void add_record(fact_values& values, const std::optional<record_ref>& record) {
    values.add(record.has_value());
    if (record)
        values.add(record->id).add(record->anchor);
}

void add_binding(fact_values& values, const prefab_placement_binding& binding) {
    values.add(binding.kind)
        .add(binding.surface_id)
        .add(binding.space_id)
        .add(binding.reference_y)
        .add(binding.search_below)
        .add(binding.search_above);
}

class product_reader {
  public:
    product_reader(fact_list& facts, const complete_map_expansion& expanded, const fact_side& side,
                   const fp::FpScope& scope)
        : facts_(facts), product_(*expanded.product), objects_(*expanded.enumeration), side_(side), scope_(scope) {}

    void read() {
        children();
        poses();
        attachments();
        seats();
        markers();
        annotations();
        roofs();
        floors();
        for (const auto& region : product_.paint_regions())
            facts_.add(check_kind::paint, {region.target}, fact_values{}.add(region.digest).add(region.regions.size()));
    }

  private:
    void children() {
        for (const auto& child : objects_.children) {
            fact_values values;
            values.add(child.instance).add(child.placement_owner).add(child.missing_height).add(child.asset_id);
            values.add(child.numeric_id).add(child.anchor);
            add_pose(values, child.pose);
            add_unordered(values, child.dependencies, [](const prefab_reference& row) {
                return fact_values{}.add(row.scope).add(row.kind).add(row.id);
            });
            if (child.payload == nullptr)
                reject(refusal(refusal_reason::prefab_state_unreadable));
            values.add(take_prefab_digest(prefab_child_digest(*child.payload)));
            facts_.add(check_kind::object, {child.key.key, child.key.kind}, values);
        }
        for (const auto& owner : objects_.owners)
            facts_.add(check_kind::object, {owner.key.key, owner.key.kind, "owner"},
                       fact_values{}.add(owner.placement));
        for (const auto& storey : objects_.storey_owners)
            facts_.add(check_kind::object, {storey.storey, "Storey", "owner"}, fact_values{}.add(storey.instance));
        for (const auto& light : objects_.light_frames) {
            fact_values values;
            values.add(light.placement).add(light.local.yaw_radians).add(light.local.scale);
            add_vector(values, light.local.position);
            facts_.add(check_kind::object, {light.light, "Light", "frame"}, values);
        }
    }

    void poses() {
        for (const auto& row : product_.transforms()) {
            const bool moved = row.kind == "Record" && side_.moves.contains(row.owner_id);
            fact_values values;
            add_pose(values, row.pose);
            values.add(moved ? std::string_view{} : row.source_digest);
            facts_.add(check_kind::object, {row.owner_id, row.kind, "pose"}, values, moved);
        }
    }

    void attachments() {
        for (const auto& row : objects_.attachments) {
            fact_values values;
            values.add(row.resource_sha256).add(row.retired);
            bool any_moved = false;
            add_unordered(values, row.children, [&](const prefab_attachment_child& child) {
                fact_values one;
                one.add(child.local_child.kind).add(child.local_child.key).add(child.world_id);
                add_pose(one, child.owner_local_pose);
                const auto move =
                    child.local_child.kind == "Record" ? side_.moves.find(child.world_id) : side_.moves.end();
                if (move == side_.moves.end())
                    return one.add(child.anchor).add(child.source_digest);
                any_moved = true;
                return one.add(child.anchor == (side_.converted ? move->second.to : move->second.from).view());
            });
            facts_.add(check_kind::object, {row.placement_id, "Placement", row.kind, row.resource_id}, values,
                       any_moved);
        }
    }

    /// The witness of a seat names the digests of whole patches, so it is no part of what is compared.
    void support(check_kind kind, std::string_view id, const support_result& result) {
        fact_values values;
        values.add(static_cast<std::uint8_t>(result.status())).add(result.world_y).add(result.space);
        add_face(values, result.face);
        values.add(result.normal.has_value());
        if (result.normal)
            values.add(result.normal->x).add(result.normal->y).add(result.normal->z);
        values.add(result.legacy.has_value());
        if (result.legacy)
            values.add(result.legacy->patch).add(result.legacy->slot).add(result.legacy->policy);
        add_record(values, result.via);
        add_texts(values, result.overlap_owners);
        facts_.add(kind, {id, "support"}, values);
    }

    void seats() {
        const auto& seating = product_.seating();
        for (const auto& row : seating.placements) {
            fact_values values;
            values.add(row.kind).add(row.asset).add(row.number).add(row.presentation.yaw_radians);
            values.add(row.presentation.scale);
            add_vector(values, row.presentation.position);
            add_texts(values, row.tags);
            facts_.add(check_kind::seat, {row.id}, values);
        }
        for (const auto& row : seating.requests) {
            fact_values values;
            add_binding(values, row.request);
            facts_.add(check_kind::seat, {row.id, "request"}, values);
        }
        for (const auto& row : seating.supports)
            support(check_kind::seat, row.id, row.answer.result);
    }

    void markers() {
        for (const auto& row : product_.markers().markers) {
            fact_values values;
            values.add(row.yaw).add(row.instance).add(row.height.has_value());
            add_point(values, row.point, scope_);
            if (row.height) {
                values.add(row.height->mode).add(row.height->space).add(row.height->world_y);
                values.add(row.height->binding.has_value());
                if (row.height->binding)
                    add_binding(values, *row.height->binding);
                add_face(values, row.height->face);
                add_record(values, row.height->via);
            }
            facts_.add(check_kind::seat, {row.value->id, "Marker"}, values);
        }
        for (const auto& row : product_.markers().supports)
            support(check_kind::seat, row.id, row.answer.result);
    }

    void annotations() {
        for (const auto& light : product_.annotations().lights) {
            fact_values values;
            add_point(values, light.point, scope_);
            facts_.add(check_kind::seat, {light.value.id, "Light"}, values);
        }
        const auto& water = product_.annotations().water;
        if (!water)
            return;
        for (const auto& body : water->bodies)
            facts_.add(check_kind::seat, {body.id, "WaterBody"},
                       fact_values{}.add(body.surface_y).add(body.medium).add(body.render_material));
        for (const auto& body : water->corners) {
            fact_values values;
            for (const auto& point : body.points)
                add_point(values, point, scope_);
            facts_.add(check_kind::seat, {body.id, "WaterBody", "corners"}, values);
        }
    }

    void roofs() {
        const auto& intent = product_.building_intent();
        for (const auto id : intent.roof_ids)
            facts_.add(check_kind::roof_plan, {id, "Placement"}, {});
        const auto ids = [&](fact_values& values, roof_id_range range) {
            values.add(range.count);
            for (const auto id : range.select(intent.reference_ids))
                values.add(id);
        };
        for (const auto& group : intent.compact_groups) {
            fact_values values;
            ids(values, group.rooms);
            facts_.add(check_kind::roof_plan, {group.id, "RoofGroup"}, values);
        }
        for (const auto& link : intent.compact_links) {
            fact_values values;
            values.add(link.roof).add(link.above_y);
            ids(values, link.rooms);
            ids(values, link.groups);
            facts_.add(check_kind::roof_plan, {link.id, "RoofLink"}, values);
        }
    }

    void floors() {
        const auto source = product_.context().source();
        for (const auto& row : source.surfaces) {
            const auto& frame = row.ground.frame;
            fact_values values;
            values.add(frame.lattice.cell_unit_metres.numerator).add(frame.lattice.cell_unit_metres.denominator);
            values.add(frame.lattice.height_unit_metres.numerator).add(frame.lattice.height_unit_metres.denominator);
            values.add(static_cast<std::uint8_t>(frame.lattice.rows)).add(frame.datum).add(row.ground.role);
            values.add(row.ground.policy).add(row.ground.paint_priority).add(row.paint_target);
            values.add(row.pose.has_value());
            if (row.pose)
                values.add(row.pose->x)
                    .add(row.pose->y)
                    .add(row.pose->z)
                    .add(row.pose->yaw_radians)
                    .add(row.pose->scale);
            values.add(row.indoor.has_value());
            if (row.indoor) {
                values.add(row.indoor->id).add(row.indoor->parent_space.id).add(row.indoor->parent_space.anchor);
                values.add(row.indoor->lower_offset_units).add(row.indoor->upper_offset_units);
                add_texts(values, row.indoor->domain_tags);
            }
            facts_.add(check_kind::floor, {row.ground.id}, values);
        }
        for (const auto& row : source.record_poses)
            facts_.add(check_kind::floor, {row.id, "Record"},
                       fact_values{}
                           .add(row.pose.x)
                           .add(row.pose.y)
                           .add(row.pose.z)
                           .add(row.pose.yaw_radians)
                           .add(row.pose.scale));
        for (const auto& row : source.storeys)
            facts_.add(check_kind::floor, {row.id, "Storey"}, fact_values{}.add(row.instance).add(row.version));
    }

    fact_list& facts_;
    const effective_product& product_;
    const effective_enumeration& objects_;
    const fact_side& side_;
    const fp::FpScope& scope_;
};

} // namespace

void add_products(fact_list& facts, const complete_map_expansion& expanded, const fact_side& side,
                  const fp::FpScope& scope) {
    product_reader(facts, expanded, side, scope).read();
}

} // namespace khaoz::worlddata::map::check
