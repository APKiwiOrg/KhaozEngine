#include "patch_write.hpp"

#include <bit>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using namespace patch_wire;

void write_unit(writer& json, std::string_view name, lattice_unit unit) {
    json.name(name);
    json.begin_object();
    value(json, "numerator", unit.numerator);
    value(json, "denominator", unit.denominator);
    json.end_object();
}

void write_patch(writer& json, const surface_patch_view& patch) {
    static_assert(std::endian::native == std::endian::little, "Map patches use little-endian packed arrays");
    json.begin_object();
    json.name("key");
    write_key(json, patch.key);
    value(json, "cellMinX", patch.rectangle.min_x);
    value(json, "cellMinZ", patch.rectangle.min_z);
    value(json, "width", patch.rectangle.width);
    value(json, "depth", patch.rectangle.depth);
    json.name("heights");
    json.base64_value(std::as_bytes(patch.heights));
    json.name("cells");
    json.base64_value(std::as_bytes(patch.cells));
    json.name("presence");
    json.base64_value(std::as_bytes(patch.presence));
    ordered_list(
        json, "cornerDependencies", patch.corner_dependencies,
        [](const corner_dependency& a, const corner_dependency& b) {
            if (const auto order = compare(a.z, b.z); order != 0)
                return order;
            return compare(a.x, b.x);
        },
        [](writer& w, const corner_dependency& item) {
            w.begin_object();
            value(w, "cornerX", item.x);
            value(w, "cornerZ", item.z);
            w.name("owner");
            w.begin_object();
            w.name("patch");
            write_key(w, item.owner);
            w.name("address");
            write_address(w, item.address);
            w.end_object();
            w.end_object();
        });
    ordered_list(
        json, "edgeSubdivisions", patch.edge_subdivisions,
        [](const edge_subdivision& a, const edge_subdivision& b) {
            if (const auto order = compare(a.z, b.z); order != 0)
                return order;
            if (const auto order = compare(a.x, b.x); order != 0)
                return order;
            return compare(a.edge, b.edge);
        },
        [](writer& w, const edge_subdivision& item) {
            w.begin_object();
            value(w, "cellX", item.x);
            value(w, "cellZ", item.z);
            value(w, "edge", static_cast<std::uint32_t>(item.edge));
            value(w, "segments", item.segments);
            w.end_object();
        });
    write_records(json, patch.records);
    json.end_object();
}

patch_bytes_result encode(const surface_patch_view& patch) noexcept {
    try {
        auto bytes = writer::write({}, [&](writer& json) {
            try {
                write_patch(json, patch);
            } catch (...) {
                // The managed writer flushes its pending bytes while unwinding a failure.
                checkpoint(json);
                throw;
            }
        });
        if (const auto limit = check_patch_encoded_size(bytes.size()))
            return *limit;
        return bytes;
    } catch (const refusal_error& failure) {
        return failure.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::invalid_argument&) {
        return refusal(refusal_reason::value_nonfinite);
    } catch (...) {
        return refusal(refusal_reason::schema_malformed).patch(patch.key);
    }
}

patch_digest_result digest(patch_bytes_result bytes) noexcept {
    if (const auto* error = std::get_if<refusal>(&bytes))
        return *error;
    try {
        constexpr char domain[] = "kemap/surface-patch/1";
        auto& text = std::get<std::string>(bytes);
        text.insert(0, domain, sizeof(domain));
        return sha256(std::as_bytes(std::span(text.data(), text.size())));
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (...) {
        return refusal(refusal_reason::schema_malformed);
    }
}

} // namespace

void patch_wire::write_water_domain(writer& json, const water_domain& domain) {
    json.begin_object();
    json.name("frame");
    json.begin_object();
    write_unit(json, "cellUnitMetres", domain.frame.cell_unit_metres);
    write_unit(json, "heightUnitMetres", domain.frame.height_unit_metres);
    value(json, "rowDirection", domain.frame.rows == row_direction::positive_z ? "PositiveZ" : "NegativeZ");
    value(json, "datum", "WorldY0");
    json.end_object();

    list(json, "rects", domain.rects, [](writer& w, const water_rect& rect) {
        w.begin_object();
        decimal(w, "minX", rect.min_x);
        decimal(w, "minZ", rect.min_z);
        decimal(w, "maxX", rect.max_x);
        decimal(w, "maxZ", rect.max_z);
        w.end_object();
    });
    list(json, "rings", domain.rings, [](writer& w, water_ring ring) {
        w.begin_object();
        list(w, "vertices", ring, write_address);
        w.end_object();
    });
    json.end_object();
}

patch_bytes_result encode_surface_patch(const surface_patch& patch) noexcept { return encode(patch.data()); }

patch_digest_result surface_patch_digest(const surface_patch& patch) noexcept {
    return digest(encode_surface_patch(patch));
}

patch_digest_result surface_record_digest(patch_key_view anchor, const topology_record& record) noexcept {
    if (blank(anchor.surface_id)) {
        auto error = refusal(refusal_reason::schema_value_required).patch(anchor).field_path("Key.SurfaceId");
        return error;
    }
    constexpr std::int32_t heights[4]{};
    constexpr surface_cell cells[1]{};
    constexpr std::uint64_t presence[] = {1};
    return digest(encode({anchor, {0, 0, 1, 1}, heights, cells, presence, {}, {}, std::span(&record, 1)}));
}

} // namespace khaoz::worlddata::map
