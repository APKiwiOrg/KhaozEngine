#include "patch_write.hpp"

#include "water_write.hpp"

#include <bit>
#include <new>

namespace khaoz::worlddata::map {
namespace {

using namespace patch_wire;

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

void checked_patch(writer& json, const surface_patch_view& patch) {
    try {
        write_patch(json, patch);
    } catch (const refusal_error& refused) {
        // The managed writer flushes its pending bytes while unwinding a refusal.
        if (refused.detail.reason != refusal_reason::out_of_memory)
            checkpoint(json);
        throw;
    }
    checkpoint(json);
}

patch_bytes_result encode(const surface_patch_view& patch) noexcept {
    try {
        auto bytes = json::writer::write({}, [&](json::writer& destination) {
            writer json(destination);
            checked_patch(json, patch);
        });
        return bytes;
    } catch (const refusal_error& failure) {
        return failure.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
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

template <typename Write> std::size_t measure(const fp::FpScope& scope, Write write) {
    std::string scratch;
    std::size_t bytes = 0;
    form_writer primitives(scope, scratch, bytes);
    writer out(primitives, bytes);
    write(out);
    return bytes;
}

} // namespace

std::size_t patch_wire::measure_patch(const fp::FpScope& scope, const surface_patch& patch) {
    return measure(scope, [&](writer& out) { checked_patch(out, patch.data()); });
}

std::size_t patch_wire::measure_record(const fp::FpScope& scope, const surface_patch& envelope) {
    static_cast<void>(measure_patch(scope, envelope));
    return measure(scope, [&](writer& out) { write_record(out, envelope.data().records.front()); });
}

void patch_wire::write_water_domain(writer& json, const water_domain& domain) {
    water_wire::write_domain(json, domain, write_address);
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
