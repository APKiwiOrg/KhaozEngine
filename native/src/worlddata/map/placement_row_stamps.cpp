#include "placement_render_rows.hpp"

#include "common/fp_scope.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"

#include <bit>

namespace khaoz::worlddata::map {
namespace {

template <typename Writer> void write_placement(Writer& writer, const placement_render_row& row) {
    writer.text(row.id);
    writer.text(row.asset);
    writer.integer(row.geometry.anchor.x);
    writer.integer(row.geometry.anchor.y);
    writer.integer(row.geometry.anchor.z);
    for (const auto value : row.geometry.matrix)
        writer.number(value);
}

class indented_cluster_array {
  public:
    indented_cluster_array(const fp::FpScope& fp, std::string& output, sha256_stream& hash)
        : output_(output), writer_(fp, output, member_order::written, hash) {
        output_.push_back('[');
    }

    void text(std::string_view value) {
        separator();
        writer_.text(value);
    }
    void integer(std::int64_t value) {
        separator();
        writer_.integer(value);
    }
    void number(float value) {
        separator();
        writer_.number(value);
    }
    void finish() {
        output_.append("\n]");
        writer_.flush();
    }

  private:
    void separator() {
        output_.append(first_ ? "\n  " : ",\n  ");
        first_ = false;
    }

    std::string& output_;
    form_writer writer_;
    bool first_ = true;
};

class row_hash_writer {
  public:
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

    void number(double value) {
        const auto bits = std::bit_cast<std::uint64_t>(value);
        const auto magnitude = bits & 0x7fffffffffffffffULL;
        integer(magnitude >= 0x7ff0000000000000ULL ? 0x7ff8000000000000ULL : bits);
    }

    [[nodiscard]] digest256 digest() const { return hash_.digest(); }

  private:
    sha256_stream hash_;
};

void write_resource(row_hash_writer& writer, const asset_graph& graph, std::string_view id) {
    const auto* resource = graph.find_resource(id);
    if (resource == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(id));
    writer.text(id);
    writer.text(resource->declaration().reference.sha256);
}

} // namespace

digest256 placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                              const placement_render_row& row) {
    row_hash_writer writer;
    writer.text("kemap/placement-row/3");
    write_placement(writer, row);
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
    writer.number(bounds.min_x);
    writer.number(bounds.min_y);
    writer.number(bounds.min_z);
    writer.number(bounds.max_x);
    writer.number(bounds.max_y);
    writer.number(bounds.max_z);
    writer.number(asset.source_units_to_metres);
    write_resource(writer, graph, asset.mesh_resource_id);
    writer.integer(asset.lod_resource_ids.size());
    for (const auto& id : asset.lod_resource_ids)
        write_resource(writer, graph, id);
    writer.integer(asset.material_resource_ids.size());
    for (const auto& id : asset.material_resource_ids)
        write_resource(writer, graph, id);
    return writer.digest();
}

std::string managed_cluster_stamp(std::string_view closure, std::span<const placement_render_row> members) {
    const fp::FpScope fp;
    sha256_stream hash;
    std::string buffer;
    indented_cluster_array writer(fp, buffer, hash);
    writer.text("kemap/native-cluster/1");
    writer.text(closure);
    writer.number(0.0F);
    for (const auto& row : members)
        write_placement(writer, row);
    writer.finish();
    return hex_text(hash.digest());
}

} // namespace khaoz::worlddata::map
