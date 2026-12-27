#include "patch_read.hpp"

namespace khaoz::worlddata::map::patch_wire {
namespace {

class record_reader {
  public:
    explicit record_reader(patch_storage& storage) : storage_(storage) {}

    record_payload read(const fp::FpScope& scope, node value, std::string_view type, std::string_view id);

  private:
    patch_key_view key(node value) { return retain_key(storage_, read_key(value)); }

    lattice_vertex vertex(node value) {
        members(value, {"surfaceId", "address"});
        const auto id = required_text(property(value, "surfaceId"), "surfaceId");
        return {storage_.intern(id), read_address(property(value, "address"))};
    }

    surface_edge_ref edge(node value) {
        members(value, {"patch", "from", "to"});
        return {key(property(value, "patch")), vertex(property(value, "from")), vertex(property(value, "to"))};
    }

    record_ref ref(node value) {
        members(value, {"id", "anchor"});
        const auto id = required_text(property(value, "id"), "id");
        return {storage_.intern(id), key(property(value, "anchor"))};
    }

    std::optional<record_ref> optional_ref(node value) {
        return value.kind() == value_kind::null ? std::nullopt : std::optional(ref(value));
    }

    std::optional<std::string_view> optional_text(node value) {
        const auto text = nullable_string(value);
        return text ? std::optional(storage_.intern(*text)) : std::nullopt;
    }

    std::span<const record_ref> refs(node value) {
        return read_list(storage_, value, [&](node item) { return ref(item); });
    }

    std::span<const boundary_ref> boundaries(node value) {
        return read_list(storage_, value, [&](node item) {
            members(item, {"record", "side"});
            return boundary_ref{ref(property(item, "record")),
                                enumeration(property(item, "side"), boundary_side::back, "side", "MapSide")};
        });
    }

    std::span<const std::int32_t> slots(node value) {
        const auto count = array_count(value, 4096, "slotCells");
        const auto cells =
            read_array(storage_, value, count, [](node item, std::size_t) { return number<std::int32_t>(item); });
        if (count == 0)
            reject(refusal(refusal_reason::value_outside_range)
                       .field_path("slotCells")
                       .actual_count(0)
                       .minimum_integer(1)
                       .maximum_integer(4096));
        std::int32_t previous = -1;
        for (std::size_t index = 0; index < count; ++index) {
            const auto cell = cells[index];
            const auto outside = cell < 0 || cell >= 4096;
            if (outside || cell <= previous) {
                auto error = refusal(outside ? refusal_reason::value_outside_range : refusal_reason::order_invalid)
                                 .field_path("slotCells")
                                 .index(static_cast<std::int32_t>(index))
                                 .actual_integer(cell);
                if (index != 0)
                    error.previous_integer(previous);
                if (outside)
                    error.minimum_integer(0).maximum_integer(4095);
                reject(error);
            }
            previous = cell;
        }
        return cells;
    }

    bound_ref bound(node value) {
        members(value, {"kind", "surfaceId", "opening"});
        return {enumeration(property(value, "kind"), bound_kind::legacy_exterior_v1, "kind", "MapBoundKind"),
                optional_text(property(value, "surfaceId")), optional_ref(property(value, "opening"))};
    }

    surface_seam seam(node value) {
        members(value, {"type", "id", "first", "second", "pairs"});
        return {edge(property(value, "first")), edge(property(value, "second")),
                read_list(storage_, property(value, "pairs"), [&](node item) {
                    members(item, {"first", "second"});
                    return vertex_pair{vertex(property(item, "first")), vertex(property(item, "second"))};
                })};
    }

    boundary_chain chain(node value, std::string_view id) {
        members(value, {"type", "id", "kind", "sourcePatch", "vertices"});
        const auto vertices = property(value, "vertices");
        const auto count = array_count(vertices, 4097, "vertices");
        if (count < 2)
            reject(refusal(refusal_reason::value_outside_range)
                       .record_id(id)
                       .field_path("vertices")
                       .actual_count(static_cast<std::int64_t>(count))
                       .minimum_integer(2)
                       .maximum_integer(4097));
        const auto source = property(value, "sourcePatch");
        return {enumeration(property(value, "kind"), chain_kind::authored, "kind", "MapChainKind"),
                source.kind() == value_kind::null ? std::nullopt : std::optional(key(source)),
                read_list(storage_, vertices, [&](node item) {
                    members(item, {"vertex", "heightUnits"});
                    const auto height = property(item, "heightUnits");
                    return chain_vertex{
                        vertex(property(item, "vertex")),
                        height.kind() == value_kind::null ? std::nullopt : std::optional(number<std::int32_t>(height))};
                })};
    }

    space_record space(node value) {
        members(value, {"type", "id", "kind", "parent", "aliasOf", "domainTags", "walls", "portals", "links"});
        return {enumeration(property(value, "kind"), space_kind::room, "kind", "MapSpaceKind"),
                optional_ref(property(value, "parent")),
                optional_ref(property(value, "aliasOf")),
                read_list(storage_, property(value, "domainTags"),
                          [&](node item) { return storage_.intern(required_text(item, "domainTags")); }),
                boundaries(property(value, "walls")),
                boundaries(property(value, "portals")),
                refs(property(value, "links"))};
    }

    prism_domain prism(const fp::FpScope& scope, node value, std::string_view id) {
        members(value, {"type", "id", "payloadVersion", "space", "parent", "instanceId", "storeyId", "footprint",
                        "lowerY", "upperY"});
        const auto version = number<std::int32_t>(property(value, "payloadVersion"));
        if (version != 1)
            reject(refusal(refusal_reason::schema_payload_version_unsupported)
                       .record_id(id)
                       .field_path("payloadVersion")
                       .actual_version(version)
                       .supported_versions({1}));
        const auto single = [&](std::string_view name) {
            float result{};
            if (json::parse_number(scope, property(value, name).number_text(), result) != json::number_status::parsed)
                throw malformed{};
            return result;
        };
        return {ref(property(value, "space")),
                ref(property(value, "parent")),
                optional_text(property(value, "instanceId")),
                optional_text(property(value, "storeyId")),
                read_water_domain(storage_, property(value, "footprint")),
                single("lowerY"),
                single("upperY")};
    }

    patch_storage& storage_;
};

record_payload record_reader::read(const fp::FpScope& scope, node value, std::string_view type, std::string_view id) {
    if (type == "seam")
        return seam(value);
    if (type == "chain")
        return chain(value, id);
    if (type == "strip") {
        members(value, {"type", "id", "lowerChain", "upperChain", "facing", "materialId"});
        return wall_strip{ref(property(value, "lowerChain")), ref(property(value, "upperChain")),
                          enumeration(property(value, "facing"), strip_facing::two_sided, "facing", "MapStripFacing"),
                          number<std::uint16_t>(property(value, "materialId"))};
    }
    if (type == "portal") {
        members(value, {"type", "id", "fromSpace", "toSpace", "interval", "bandBottom", "bandTop"});
        return cave_portal{ref(property(value, "fromSpace")), ref(property(value, "toSpace")),
                           read_list(storage_, property(value, "interval"), [&](node item) { return vertex(item); }),
                           ref(property(value, "bandBottom")), optional_ref(property(value, "bandTop"))};
    }
    if (type == "opening") {
        members(value, {"type", "id", "patch", "slotCells"});
        return horizontal_opening{key(property(value, "patch")), slots(property(value, "slotCells"))};
    }
    if (type == "link") {
        members(value, {"type", "id", "upperSpace", "lowerSpace", "openings", "portals", "geometryOwners"});
        return vertical_link{ref(property(value, "upperSpace")), ref(property(value, "lowerSpace")),
                             refs(property(value, "openings")), refs(property(value, "portals")),
                             refs(property(value, "geometryOwners"))};
    }
    if (type == "space")
        return space(value);
    if (type == "prism")
        return prism(scope, value, id);
    if (type == "footprint") {
        members(value, {"type", "id", "space", "lattice", "slotCells", "lower", "upper"});
        return space_footprint{ref(property(value, "space")), key(property(value, "lattice")),
                               slots(property(value, "slotCells")), bound(property(value, "lower")),
                               bound(property(value, "upper"))};
    }
    reject(refusal(refusal_reason::operation_kind_unsupported).record_id(id).field_path("type").actual_text(type));
}

} // namespace

topology_record read_record(patch_storage& storage, const fp::FpScope& scope, node value) {
    const auto type = nullable_string(property(value, "type"));
    if (!type)
        reject(refusal(refusal_reason::schema_value_required).field_path("type"));
    const auto id = required_text(property(value, "id"), "id");
    return {storage.intern(id), record_reader(storage).read(scope, value, *type, id)};
}

} // namespace khaoz::worlddata::map::patch_wire
