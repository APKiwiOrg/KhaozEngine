#include "placement_stamps.hpp"

#include "asset_graph.hpp"
#include "placement_render_rows.hpp"
#include "refusal_error.hpp"

#include <algorithm>
#include <bit>
#include <cstdint>
#include <span>

namespace khaoz::worlddata::map {
namespace {

/// Every text brings its length and every list its count, so no two inputs share their bytes.
class stamp_writer {
  public:
    explicit stamp_writer(sha256_stream& hash) noexcept : hash_(hash) {}

    template <typename Integer> void integer(Integer input) {
        auto value = static_cast<std::uint64_t>(input);
        std::array<std::byte, 8> bytes{};
        for (auto& byte : bytes) {
            byte = std::byte(value & 0xffU);
            value >>= 8U;
        }
        hash_.append(bytes);
    }
    void text(std::string_view value) {
        integer(value.size());
        hash_.append(std::as_bytes(std::span(value)));
    }
    void number(double value) { integer(std::bit_cast<std::uint64_t>(value)); }
    void number(float value) { integer(std::bit_cast<std::uint32_t>(value)); }
    void place(const submission_anchor& anchor) {
        integer(anchor.x);
        integer(anchor.y);
        integer(anchor.z);
    }

  private:
    sha256_stream& hash_;
};

drawn_stamp sealed(const sha256_stream& hash) {
    drawn_stamp stamp;
    const auto digest = hash.digest();
    const auto rest = std::ranges::copy(std::as_bytes(std::span(drawn_stamp::maker)), stamp.value.begin()).out;
    std::copy_n(digest.begin(), stamp.value.end() - rest, rest);
    return stamp;
}

void write_resource(stamp_writer& writer, const asset_graph& graph, std::string_view id) {
    const auto* resource = graph.find_resource(id);
    if (resource == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(id));
    writer.text(id);
    writer.text(resource->declaration().reference.sha256);
}

} // namespace

drawn_stamp placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                                const placement_render_row& row) {
    sha256_stream hash;
    stamp_writer writer(hash);
    writer.text("placement-row");
    writer.text(row.id);
    writer.text(row.asset);
    writer.place(row.geometry.anchor);
    for (const auto value : row.geometry.matrix)
        writer.number(value);
    writer.integer(row.roof);
    writer.integer(row.number.has_value());
    if (row.number)
        writer.integer(*row.number);
    writer.integer(row.cell.has_value());
    if (row.cell) {
        writer.text(row.cell->layer);
        writer.integer(row.cell->x);
        writer.integer(row.cell->z);
        writer.integer(row.cell->plane);
        writer.integer(row.cell->cohort);
    }
    const auto& bounds = row.geometry.bounds;
    for (const auto value : {bounds.min_x, bounds.min_y, bounds.min_z, bounds.max_x, bounds.max_y, bounds.max_z})
        writer.number(value);
    writer.number(asset.source_units_to_metres);
    write_resource(writer, graph, asset.mesh_resource_id);
    for (const auto* list : {&asset.lod_resource_ids, &asset.material_resource_ids}) {
        writer.integer(list->size());
        for (const auto& id : *list)
            write_resource(writer, graph, id);
    }
    return sealed(hash);
}

cell_stamp_writer::cell_stamp_writer(const cell_stamp_head& head) {
    stamp_writer writer(hash_);
    writer.text("placement-cell");
    writer.place(head.anchor);
    writer.number(head.weld_cell);
    writer.text(head.policy);
    writer.integer(head.members);
}

void cell_stamp_writer::add(const cell_stamp_member& member) {
    stamp_writer writer(hash_);
    writer.text(member.id);
    writer.text(member.asset);
    writer.text(member.tier_sha256);
    writer.number(member.units_to_metres);
    writer.place(member.anchor);
    for (const auto value : member.matrix)
        writer.number(value);
    writer.integer(member.weld.has_value());
    if (member.weld)
        for (const auto value : {member.weld->x, member.weld->y, member.weld->z, member.weld->scale, member.weld->yaw})
            writer.number(value);
}

drawn_stamp cell_stamp_writer::finish() const { return sealed(hash_); }

drawn_stamp roof_outline_stamp(const drawn_stamp& cell, std::string_view member) {
    sha256_stream hash;
    stamp_writer writer(hash);
    writer.text("roof-outline");
    hash.append(cell.value);
    writer.text(member);
    return sealed(hash);
}

} // namespace khaoz::worlddata::map
