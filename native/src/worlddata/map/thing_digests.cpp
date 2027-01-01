#include "thing_digests.hpp"

#include "folder_hash.hpp"
#include "folder_shapes.hpp"
#include "map_text.hpp"
#include "prefab_child_codec.hpp"

#include <algorithm>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

template <typename Body> std::string thing_digest(const fp::FpScope& scope, std::string_view kind, const Body& body) {
    return short_hex(hash_named_list(scope, "kemap/thing/1", [&](form_writer& out) {
        out.text(kind);
        body(out);
    }));
}

void write_optional(form_writer& out, std::optional<std::string_view> value) {
    if (value)
        out.encoded(*value);
    else
        out.null();
}

/// Adds the floors on which the points of a record lie.
void add_floors(const canonical_object& record, std::map<std::string, std::string_view, ordinal_less>& floors) {
    const auto type = record.at("type");
    const auto add = [&](std::string_view holder) {
        const auto id = canonical_object(holder).at("surfaceId");
        floors.try_emplace(canonical_decoded(id), id);
    };
    if (type == "\"chain\"") {
        for (const auto vertex : canonical_elements(record.at("vertices")))
            add(canonical_object(vertex).at("vertex"));
    } else if (type == "\"portal\"") {
        for (const auto vertex : canonical_elements(record.at("interval")))
            add(vertex);
    } else if (type == "\"seam\"") {
        for (const auto* side : {"first", "second"})
            for (const auto* end : {"from", "to"})
                add(canonical_object(record.at(side)).at(end));
    } else if (type == "\"footprint\"") {
        add(record.at("lattice"));
    } else if (type == "\"opening\"") {
        add(record.at("patch"));
    }
}

void write_paint(form_writer& out, std::span<const paint_dependency> targets) {
    if (targets.empty())
        return;
    out.array([&] {
        out.text("paint-targets");
        for (const auto& target : targets)
            out.array([&] {
                out.text(target.id);
                out.integer(target.cell.numerator);
                out.integer(target.cell.denominator);
                if (target.pose)
                    prefab_wire::write_effective_transform(out, *target.pose);
                else
                    out.null();
            });
    });
}

void write_outside(form_writer& out, const outside_things& outside) {
    if (outside.floors.empty() && outside.chains.empty())
        return;
    out.array([&] {
        for (const auto& [floor, pose] : outside.floors)
            out.array([&] {
                out.text(floor);
                prefab_wire::write_effective_transform(out, pose);
            });
    });
    if (outside.chains.empty())
        return;
    out.array([&] {
        for (const auto& chain : outside.chains)
            out.text(chain);
    });
}

} // namespace

thing_digests::thing_digests(const fp::FpScope& scope, const square_rows& square) : scope_(scope) {
    for (const auto row : square.of(thing_list::transform)) {
        const canonical_object transform(row);
        transforms_.try_emplace({transform.at("kind"), transform.at("ownerId")}, transform.at("transform"));
    }
    for (const auto row : square.of(thing_list::attachment)) {
        canonical_object attachment(row);
        const auto placement = attachment.at("placementId");
        if (attachment.at("kind") == "\"Support\"")
            supports_.emplace(placement, std::move(attachment));
    }
    for (const auto row : square.of(thing_list::surface))
        floors_.try_emplace(canonical_object(row).at("id"), row);
}

std::optional<std::string_view> thing_digests::transform(std::string_view kind, std::string_view id) const {
    const auto found = transforms_.find({kind, id});
    return found == transforms_.end() ? std::nullopt : std::optional(found->second);
}

void thing_digests::write_transform(form_writer& out, std::string_view kind, std::string_view id) const {
    write_optional(out, transform(kind, id));
}

std::string thing_digests::placement(std::string_view row, const outside_things& outside) const {
    const auto id = canonical_object(row).at("id");
    return thing_digest(scope_, "placement", [&](form_writer& out) {
        write_placement_shape(out, row);
        out.array([&] {
            const auto [first, last] = supports_.equal_range(id);
            for (auto at = first; at != last; ++at)
                write_attachment_row(out, at->second);
        });
        write_transform(out, "\"Placement\"", id);
        write_outside(out, outside);
        write_paint(out, outside.paint);
    });
}

std::string thing_digests::instance(std::string_view row, const outside_things& outside) const {
    return thing_digest(scope_, "instance", [&](form_writer& out) {
        write_instance_shape(out, canonical_object(row));
        write_outside(out, outside);
        write_paint(out, outside.paint);
    });
}

std::string thing_digests::light(std::string_view row) const {
    return thing_digest(scope_, "light", [&](form_writer& out) {
        out.encoded(row);
        write_transform(out, "\"Light\"", canonical_object(row).at("id"));
    });
}

std::string thing_digests::water(std::string_view row) const {
    return thing_digest(scope_, "water", [&](form_writer& out) {
        write_water_shape(out, row);
        write_transform(out, "\"WaterBody\"", canonical_object(row).at("id"));
    });
}

std::string thing_digests::patch(std::string_view row, const std::optional<paint_dependency>& paint) const {
    const canonical_object patch(row);
    const auto floor = canonical_object(patch.at("key")).at("surfaceId");
    return thing_digest(scope_, "patch", [&](form_writer& out) {
        write_ground_row(out, patch);
        const auto found = floors_.find(floor);
        write_optional(out, found == floors_.end() ? std::nullopt : std::optional(found->second));
        write_transform(out, "\"Surface\"", floor);
        if (paint)
            write_paint(out, std::span(&*paint, 1));
    });
}

std::string thing_digests::record(std::string_view row, const thing_sources& sources) const {
    const canonical_object record(row);
    std::map<std::string, std::string_view, ordinal_less> floors;
    add_floors(record, floors);
    // Before the hash starts, because a new chain runs one of its own.
    std::vector<std::string> chains;
    chains.reserve(4);
    for (const auto* name : {"lowerChain", "upperChain", "bandBottom", "bandTop"})
        if (const auto reference = record.find(name); reference && *reference != "null")
            chains.push_back(sources.chain(*reference));
    return thing_digest(scope_, "record", [&](form_writer& out) {
        write_record_shape(out, row);
        write_transform(out, "\"Record\"", record.at("id"));
        out.array([&] {
            for (const auto& chain : chains)
                out.text(chain);
        });
        out.array([&] {
            for (const auto& [name, floor] : floors)
                if (const auto transform = sources.floor_transform(floor))
                    out.array([&] {
                        out.encoded(floor);
                        out.encoded(*transform);
                    });
        });
    });
}

std::optional<std::string> reach_digest(const fp::FpScope& scope, std::span<const reach_row> rows) {
    const auto walked = [](const reach_row& row) { return row.kind != "\"light\""; };
    if (std::ranges::none_of(rows, walked))
        return std::nullopt;
    return short_hex(hash_named_list(scope, "kemap/reach/1", [&](form_writer& out) {
        out.array([&] {
            for (const auto& row : rows)
                if (walked(row))
                    out.array([&] {
                        for (const auto value : {row.kind, row.id, row.anchor})
                            out.encoded(value);
                        out.integer(row.owner.x);
                        out.integer(row.owner.z);
                        out.encoded(row.digest);
                    });
        });
    }));
}

} // namespace khaoz::worlddata::map
