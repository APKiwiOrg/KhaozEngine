#include "patch_checks.hpp"
#include "patch_write.hpp"
#include "topology_order.hpp"

#include "water_write.hpp"

#include "int128.hpp"

#include <cmath>
#include <set>

namespace khaoz::worlddata::map::patch_wire {
namespace {

struct text_field {
    std::string_view value;
    std::string_view name;
};

void require_text_size(text_field input) {
    if (const auto length = utf16_length(input.value); length > max_patch_encoded_bytes)
        reject(patch_payload_limit().field_path(input.name).actual_count(static_cast<std::int64_t>(length)));
}

void text(writer& json, std::string_view name, std::optional<std::string_view> input) {
    if (!input || blank(*input)) {
        auto error = refusal(refusal_reason::schema_value_required).field_path(name);
        if (input)
            error.actual_text(*input);
        reject(error);
    }
    require_text_size({.value = *input, .name = name});
    value(json, name, *input);
}

void nullable(writer& json, std::string_view name, std::optional<std::string_view> input) {
    if (input)
        value(json, name, *input);
    else
        value(json, name, nullptr);
}

int address_order(lattice_address a, lattice_address b) noexcept {
    const auto coordinate = [&](std::int64_t x, std::int64_t y) {
        if ((x < 0) != (y < 0))
            return x < 0 ? -1 : 1;
        const auto x_scaled = product(magnitude(x), static_cast<std::uint64_t>(b.denominator));
        const auto y_scaled = product(magnitude(y), static_cast<std::uint64_t>(a.denominator));
        return x < 0 ? compare(y_scaled, x_scaled) : compare(x_scaled, y_scaled);
    };
    if (const auto order = coordinate(a.z, b.z); order != 0)
        return order;
    return coordinate(a.x, b.x);
}

int vertex_order(const lattice_vertex& a, const lattice_vertex& b) noexcept {
    if (const auto order = ordinal_compare(a.surface_id, b.surface_id); order != 0)
        return order;
    return address_order(a.address, b.address);
}

} // namespace

int pair_order(const vertex_pair& a, const vertex_pair& b) noexcept {
    if (const auto order = vertex_order(a.first, b.first); order != 0)
        return order;
    return vertex_order(a.second, b.second);
}

int ref_order(const record_ref& a, const record_ref& b) noexcept {
    if (const auto order = ordinal_compare(a.id, b.id); order != 0)
        return order;
    return key_compare(a.anchor, b.anchor);
}

int boundary_order(const boundary_ref& a, const boundary_ref& b) noexcept {
    if (const auto order = ref_order(a.record, b.record); order != 0)
        return order;
    return compare(a.side, b.side);
}

namespace {

template <auto Largest>
std::uint32_t enum_number(std::string_view field, decltype(Largest) input, std::string_view type_name) {
    const auto scalar = static_cast<std::uint8_t>(input);
    if (scalar > static_cast<std::uint8_t>(Largest))
        reject(refusal(refusal_reason::schema_enum_unsupported)
                   .field_path(field)
                   .actual_integer(scalar)
                   .enum_type(type_name));
    return scalar;
}

template <auto Largest>
void enum_value(writer& json, std::string_view field, decltype(Largest) input, std::string_view type_name) {
    value(json, field, enum_number<Largest>(field, input, type_name));
}

void finite_value(writer& json, std::string_view field, float number) {
    if (!std::isfinite(number))
        reject(refusal(refusal_reason::value_nonfinite));
    value(json, field, number);
}

void require_address(lattice_address address) {
    if (address.denominator < 1 || address.denominator > 64)
        reject(refusal(refusal_reason::value_outside_range)
                   .resolution_status(2)
                   .field_path("denominator")
                   .actual_integer(address.denominator)
                   .minimum_integer(1)
                   .maximum_integer(64));
}

void emit_address(writer& json, lattice_address address) { water_wire::write_address(json, address); }

void vertex(writer& json, const lattice_vertex& input) {
    require_address(input.address);
    json.begin_object();
    text(json, "surfaceId", input.surface_id);
    json.name("address");
    emit_address(json, input.address);
    json.end_object();
}

void edge(writer& json, std::string_view name, const surface_edge_ref& input) {
    json.name(name);
    json.begin_object();
    json.name("patch");
    write_key(json, input.patch);
    json.name("from");
    vertex(json, input.from);
    json.name("to");
    vertex(json, input.to);
    json.end_object();
}

void ref(writer& json, const record_ref& input) {
    json.begin_object();
    text(json, "id", input.id);
    json.name("anchor");
    write_key(json, input.anchor);
    json.end_object();
}

void ref(writer& json, std::string_view name, const std::optional<record_ref>& input) {
    json.name(name);
    if (input)
        ref(json, *input);
    else
        json.value(nullptr);
}

void refs(writer& json, std::string_view name, std::span<const record_ref> input) {
    wire_count(input.size(), 32);
    checked_ordered_list(json, name, input, ref_order, [](writer& w, const record_ref& entry) { ref(w, entry); });
}

void boundaries(writer& json, std::string_view name, std::span<const boundary_ref> input) {
    wire_count(input.size(), 40);
    checked_ordered_list(json, name, input, boundary_order, [](writer& w, const boundary_ref& entry) {
        const auto side = enum_number<boundary_side::back>("side", entry.side, "MapSide");
        w.begin_object();
        ref(w, "record", entry.record);
        value(w, "side", side);
        w.end_object();
    });
}

void bound(writer& json, std::string_view name, const bound_ref& input) {
    json.name(name);
    const auto kind = enum_number<bound_kind::legacy_exterior_v1>("kind", input.kind, "MapBoundKind");
    json.begin_object();
    value(json, "kind", kind);
    if (input.surface_id)
        text(json, "surfaceId", input.surface_id);
    else
        value(json, "surfaceId", nullptr);
    ref(json, "opening", input.opening);
    json.end_object();
}

void slots(writer& json, std::span<const std::int32_t> input) {
    check_slot_cells(input);
    checked_list(json, "slotCells", input, [](writer& w, auto cell) { w.value(cell); });
}

class record_writer {
  public:
    explicit record_writer(writer& json, std::string_view id) : json_(json), id_(id) {}

    void operator()(const surface_seam& input) const {
        start("seam");
        wire_count(input.pairs.size(), 64);
        edge(json_, "first", input.first);
        edge(json_, "second", input.second);
        checked_ordered_list(json_, "pairs", input.pairs, pair_order, [](writer& w, const vertex_pair& pair) {
            w.begin_object();
            w.name("first");
            vertex(w, pair.first);
            w.name("second");
            vertex(w, pair.second);
            w.end_object();
        });
    }

    void operator()(const boundary_chain& input) const {
        start("chain");
        check_chain_length(input.vertices.size(), id_);
        enum_value<chain_kind::authored>(json_, "kind", input.kind, "MapChainKind");
        json_.name("sourcePatch");
        if (input.source_patch)
            write_key(json_, *input.source_patch);
        else
            json_.value(nullptr);
        checked_list(json_, "vertices", input.vertices, [](writer& w, const chain_vertex& entry) {
            w.begin_object();
            w.name("vertex");
            vertex(w, entry.vertex);
            if (entry.height_units)
                value(w, "heightUnits", *entry.height_units);
            else
                value(w, "heightUnits", nullptr);
            w.end_object();
        });
    }

    void operator()(const wall_strip& input) const {
        start("strip");
        ref(json_, "lowerChain", input.lower_chain);
        ref(json_, "upperChain", input.upper_chain);
        enum_value<strip_facing::two_sided>(json_, "facing", input.facing, "MapStripFacing");
        value(json_, "materialId", static_cast<std::uint32_t>(input.material_id));
    }

    void operator()(const cave_portal& input) const {
        start("portal");
        wire_count(input.interval.size(), 40);
        ref(json_, "fromSpace", input.from_space);
        ref(json_, "toSpace", input.to_space);
        checked_list(json_, "interval", input.interval, vertex);
        ref(json_, "bandBottom", input.band_bottom);
        ref(json_, "bandTop", input.band_top);
    }

    void operator()(const horizontal_opening& input) const {
        start("opening");
        json_.name("patch");
        write_key(json_, input.patch);
        slots(json_, input.slot_cells);
    }

    void operator()(const vertical_link& input) const {
        start("link");
        ref(json_, "upperSpace", input.upper_space);
        ref(json_, "lowerSpace", input.lower_space);
        refs(json_, "openings", input.openings);
        refs(json_, "portals", input.portals);
        refs(json_, "geometryOwners", input.geometry_owners);
    }

    void operator()(const space_record& input) const {
        start("space");
        wire_count(input.domain_tags.size(), 3);
        enum_value<space_kind::room>(json_, "kind", input.kind, "MapSpaceKind");
        ref(json_, "parent", input.parent);
        ref(json_, "aliasOf", input.alias_of);
        checked_ordered_list(
            json_, "domainTags", input.domain_tags, ordinal_compare, [](writer& w, std::string_view tag) {
                if (blank(tag))
                    reject(refusal(refusal_reason::schema_value_required).field_path("domainTags").actual_text(tag));
                require_text_size({.value = tag, .name = "domainTags"});
                w.value(tag);
            });
        boundaries(json_, "walls", input.walls);
        boundaries(json_, "portals", input.portals);
        refs(json_, "links", input.links);
    }

    void operator()(const prism_domain& input) const {
        start("prism");
        value(json_, "payloadVersion", 1);
        ref(json_, "space", input.space);
        ref(json_, "parent", input.parent);
        nullable(json_, "instanceId", input.instance_id);
        text(json_, "storeyId", input.storey_id);
        json_.name("footprint");
        write_water_domain(json_, input.footprint);
        finite_value(json_, "lowerY", input.lower_y);
        finite_value(json_, "upperY", input.upper_y);
    }

    void operator()(const space_footprint& input) const {
        start("footprint");
        ref(json_, "space", input.space);
        json_.name("lattice");
        write_key(json_, input.lattice);
        slots(json_, input.slot_cells);
        bound(json_, "lower", input.lower);
        bound(json_, "upper", input.upper);
    }

  private:
    void start(std::string_view type) const {
        value(json_, "type", type);
        text(json_, "id", id_);
    }

    writer& json_;
    std::string_view id_;
};

} // namespace

void wire_count(std::size_t count, std::size_t minimum_item_bytes) {
    if (count > max_patch_encoded_bytes / minimum_item_bytes)
        reject(patch_payload_limit().actual_count(static_cast<std::int64_t>(count)));
}

void write_key(writer& json, patch_key_view key) {
    if (blank(key.surface_id))
        reject(refusal(refusal_reason::schema_value_required)
                   .patch(key)
                   .field_path("surfaceId")
                   .actual_text(key.surface_id));
    require_text_size({.value = key.surface_id, .name = "surfaceId"});
    json.begin_object();
    value(json, "surfaceId", key.surface_id);
    decimal(json, "slotX", key.slot_x);
    decimal(json, "slotZ", key.slot_z);
    json.end_object();
}

void write_address(writer& json, lattice_address address) {
    require_address(address);
    emit_address(json, address);
}

void write_record(writer& json, const topology_record& record) {
    json.begin_object();
    std::visit(record_writer(json, record.id), record.value);
    json.end_object();
}

void write_records(writer& json, std::span<const topology_record> records) {
    if (records.size() > max_patch_encoded_bytes / 24)
        reject(patch_payload_limit().field_path("records").actual_count(static_cast<std::int64_t>(records.size())));
    std::set<std::string_view> ids;
    for (std::size_t i = 0; i < records.size(); ++i) {
        const auto id = records[i].id;
        if (blank(id))
            reject(refusal(refusal_reason::schema_value_required).field_path("id").actual_text(id));
        if (const auto length = utf16_length(id); length > max_patch_encoded_bytes)
            reject(patch_payload_limit().field_path("id").actual_count(static_cast<std::int64_t>(length)));
        if (!ids.insert(id).second)
            reject(refusal(refusal_reason::identity_duplicate)
                       .record_id(id)
                       .field_path("id")
                       .index(static_cast<std::int32_t>(i)));
    }
    ordered_list(
        json, "records", records,
        [](const topology_record& a, const topology_record& b) { return ordinal_compare(a.id, b.id); },
        [](writer& w, const topology_record& record) {
            write_record(w, record);
            checkpoint(w);
        });
}

} // namespace khaoz::worlddata::map::patch_wire
