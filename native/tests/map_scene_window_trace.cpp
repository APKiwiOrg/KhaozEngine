#include "map_scene_window_trace.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <charconv>
#include <optional>
#include <ostream>
#include <variant>

namespace map_scene_trace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;

namespace {

template <typename Float, typename UInt> Float float_bits(std::string_view text) {
    UInt bits{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), bits, 16);
    REQUIRE(error == std::errc{});
    REQUIRE(end == text.data() + text.size());
    return std::bit_cast<Float>(bits);
}

float float_value(std::string_view text) { return float_bits<float, std::uint32_t>(text); }
double double_value(std::string_view text) { return float_bits<double, std::uint64_t>(text); }

std::string json_string(std::string_view json) { return json_value::document(json).string().decoded().value_or(""); }

float_xz point(const json_value& value) {
    return {float_value(member_text(value, "X")), float_value(member_text(value, "Y"))};
}

scene_box box(std::string_view json) {
    const auto value = json_value::document(json);
    return {double_value(member_text(value, "MinX")), double_value(member_text(value, "MinY")),
            double_value(member_text(value, "MinZ")), double_value(member_text(value, "MaxX")),
            double_value(member_text(value, "MaxY")), double_value(member_text(value, "MaxZ"))};
}

template <typename Row, typename Write> std::string trace_column(std::span<const Row> rows, Write write) {
    const khaoz::fp::FpScope scope;
    std::string text;
    auto hash = digest_stream("");
    form_writer writer(scope, text, member_order::written);
    for (const auto& row : rows) {
        write(writer, row);
        text.push_back('\n');
        hash.append(std::as_bytes(std::span(text)));
        text.clear();
    }
    return std::to_string(rows.size()) + ":" + hex_text(hash.digest());
}

std::string witness_keys(std::span<const scene_resource_identity> keys) {
    return trace_column(keys, [](form_writer& out, const scene_resource_identity& key) {
        out.array([&] {
            out.text(key.kind);
            out.text(key.id);
        });
    });
}

std::string patch_coverage(std::span<const effective_patch_input> patches) {
    return trace_column(patches, [](form_writer& out, const effective_patch_input& row) {
        const auto key = row.patch->data().key;
        out.object({{"Key",
                     [&] {
                         out.object({{"SurfaceId", [&] { out.text(key.surface_id); }},
                                     {"SlotX", [&] { out.integer(key.slot_x); }},
                                     {"SlotZ", [&] { out.integer(key.slot_z); }}});
                     }},
                    {"Digest", [&] { out.text(row.digest); }}});
    });
}

std::string density_coverage(const scene_foliage_result& acquired) {
    struct density_fact {
        std::string_view layer;
        const foliage::density_pack_row* chunk;
    };
    std::vector<density_fact> rows;
    for (const auto& layer : acquired.layers)
        for (const auto& density : layer.densities)
            if (const auto& chunk = density.chunk)
                rows.push_back({layer.description->id, &*chunk});
    return trace_column(std::span<const density_fact>(rows), [](form_writer& out, const density_fact& row) {
        out.object({{"Layer", [&] { out.text(row.layer); }},
                    {"Key",
                     [&] {
                         out.object({{"X", [&] { out.integer(row.chunk->key.x); }},
                                     {"Z", [&] { out.integer(row.chunk->key.z); }}});
                     }},
                    {"Sha256", [&] { out.text(hex_text(row.chunk->sha256)); }}});
    });
}

std::string_view column_hash(std::string_view expected) {
    const auto end = expected.find(':');
    return expected.substr(0, end == std::string_view::npos ? end : end + 65);
}

/// The recorded rows of a column, which only a full row has.
std::vector<std::string> full_column(std::string_view column) {
    std::vector<std::string> rows;
    if (const auto known = column_hash(column).size() + 1; column.size() > known)
        json_value::document(column.substr(known)).for_each_element([&](std::size_t, const json_value& row) {
            rows.push_back(row.string().decoded().value_or(""));
        });
    return rows;
}

/// Where the placements stand, and what the buildings paint.
void compare_full_columns(const effective_product& product, std::span<const std::string_view> row) {
    const auto stands = full_column(row[29]);
    const auto paints = full_column(row[44]);
    if (stands.empty() && paints.empty())
        return;
    const auto& placements = product.seating().placements;
    REQUIRE(placements.size() == stands.size());
    for (std::size_t at = 0; at < stands.size(); ++at) {
        const auto expected = json_value::document(stands[at]);
        const auto place = member_named(filled(member_named(expected, "Transform")), "Position");
        REQUIRE(place);
        const auto& stand = placements[at].presentation.position;
        CAPTURE(placements[at].id);
        CHECK(placements[at].id == member_text(expected, "PlacementId"));
        CHECK(stand.x == float_value(member_text(filled(place), "X")));
        CHECK(stand.y == float_value(member_text(filled(place), "Y")));
        CHECK(stand.z == float_value(member_text(filled(place), "Z")));
    }
    const auto regions = product.paint_regions();
    REQUIRE(regions.size() == paints.size());
    for (std::size_t at = 0; at < paints.size(); ++at) {
        const auto expected = json_value::document(paints[at]);
        CHECK(regions[at].target == member_text(expected, "Key"));
        CHECK(regions[at].digest == member_text(filled(member_named(expected, "Value")), "Digest"));
    }
}

} // namespace

window_scope::window_scope(std::span<const std::string_view> row) {
    value.channels = static_cast<scene_channels>(number_of<unsigned>(row[3]));
    value.draw = box(row[4]);
    value.motion_padding = double_value(json_string(row[5]));
    value.surfaces.minimum = point(json_value::document(row[6]));
    value.surfaces.maximum = point(json_value::document(row[7]));
    if (row[8] != "null")
        value.surfaces.min_y = float_value(json_string(row[8]));
    if (row[9] != "null")
        value.surfaces.max_y = float_value(json_string(row[9]));
    if (row[10] != "null") {
        json_value::document(row[10]).for_each_element(
            [&](std::size_t, const json_value& id) { spaces.push_back(id.string().decoded().value_or("")); });
        names.reserve(spaces.size());
        for (const auto& space : spaces)
            names.push_back(space);
        value.surfaces.space_ids = names;
    }
    value.surfaces.roles = scene_roles;
}

std::string_view status_name(scoped_scene_status value) {
    constexpr std::array<std::string_view, 10> labels{
        "CompleteForScope", "WholeWorldComplete", "Incomplete", "Missing",    "Corrupt", "Stale",
        "CapacityExceeded", "NotRepresentable",   "Invalid",    "OutOfMemory"};
    return labels.at(static_cast<std::size_t>(value));
}

space_scope point_seat(float x, float z) {
    space_scope seat{};
    seat.minimum = seat.maximum = {x, z};
    seat.roles = scene_roles;
    return seat;
}

std::vector<space_scope> point_seats(std::string_view json) {
    std::vector<space_scope> seats;
    json_value::document(json).for_each_element([&](std::size_t, const json_value& row) {
        const auto at = point(row);
        seats.push_back(point_seat(at.x, at.z));
    });
    return seats;
}

void compare_witness(const scene_acquisition_result& result, std::span<const std::string_view> row) {
    CHECK(status_name(result.status) == row[11]);
    CHECK(result.capacity.has_value() == (row[13] != "-"));
    if (result.capacity && row[13] != "-") {
        const auto& denial = *result.capacity;
        const auto values = columns<3>(row[13], ',');
        CHECK(denial.budget().view() == values[0]);
        CHECK(std::to_string(denial.actual_count()) == values[1]);
        CHECK(std::to_string(denial.limit()) == values[2]);
    }
    const auto& witness = result.witness;
    CHECK(witness.closure_hash == row[17]);
    CHECK(witness.generation == row[18]);
    CHECK(witness.scope_digest == row[19]);
    CHECK(witness.complete_for_scope == (row[20] == "1"));
    CHECK(witness.whole_world_complete == (row[21] == "1"));
    CHECK(witness_keys(witness.required) == column_hash(row[22]));
    CHECK(witness_keys(witness.present) == column_hash(row[23]));
    CHECK(witness_keys(witness.known_empty) == column_hash(row[24]));
    CHECK(witness_keys(witness.unavailable) == column_hash(row[25]));
}

void compare_product(const scoped_scene& value, std::span<const std::string_view> row) {
    CHECK(value.product().context().source().digest == row[26]);
    CHECK(value.product().annotation_digest() == row[27]);
    CHECK(value.surfaces().size() == number_of<std::size_t>(row[45].substr(0, row[45].find(':'))));
    CHECK(patch_coverage(value.patches()) == column_hash(row[46]));
    if (const auto* foliage = value.foliage())
        CHECK(density_coverage(*foliage) == column_hash(row[49]));
    else
        CHECK(row[49] == "-");
    compare_full_columns(value.product(), row);
    const auto view = value.surface_view();
    CHECK(view.status == space_acquire_status::complete);
    CHECK(view.witness.query_policy_version == 2);
    constexpr std::size_t counted_digest_size = 66;
    if (const auto colon = row[50].find(':');
        colon != std::string_view::npos && row[50].size() > colon + counted_digest_size) {
        const auto full = json_value::document(row[50].substr(colon + counted_digest_size));
        full.for_each_element([&](std::size_t at, const json_value& text) {
            if (at != 0)
                return;
            const auto contents = text.string().decoded().value_or("");
            const auto summary = json_value::document(contents);
            const auto witness = member_named(summary, "ReadWitness");
            if (!witness) {
                FAIL("Full surface trace has no read witness");
                return;
            }
            CHECK(view.scope_digest == member_text(summary, "Digest"));
            CHECK(view.witness.scoped_digest == member_text(*witness, "ScopedDigest"));
            CHECK(view.witness.snapshot_id == member_text(*witness, "SnapshotId"));
        });
    }
}

std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view scene) {
    const auto lease = map.lease();
    const auto assets = verify_assets(source(*lease.picture().root, scene));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    return std::get<std::shared_ptr<const scene_generation>>(captured);
}

} // namespace map_scene_trace
