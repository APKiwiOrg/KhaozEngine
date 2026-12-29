#include "placement_render_rows.hpp"

#include "common/fp_scope.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"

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

void write_resource(form_writer& writer, const asset_graph& graph, std::string_view id) {
    const auto* resource = graph.find_resource(id);
    if (resource == nullptr)
        reject(refusal(refusal_reason::reference_missing).resource_id(id));
    writer.text(id);
    writer.text(resource->declaration().reference.sha256);
}

} // namespace

std::string placement_row_stamp(const asset_graph& graph, const asset_descriptor& asset,
                                const placement_render_row& row) {
    const fp::FpScope fp;
    sha256_stream hash;
    std::string buffer;
    form_writer writer(fp, buffer, member_order::written, hash);
    writer.array([&] {
        writer.text("kemap/placement-row/1");
        write_placement(writer, row);
        if (row.number)
            writer.integer(*row.number);
        else
            writer.null();
        if (row.cell)
            writer.array([&] {
                writer.text(row.cell->layer);
                writer.integer(row.cell->x);
                writer.integer(row.cell->z);
                writer.integer(row.cell->plane);
                writer.integer(row.cell->cohort);
            });
        else
            writer.null();
        const auto& bounds = row.geometry.bounds;
        writer.number(bounds.min_x);
        writer.number(bounds.min_y);
        writer.number(bounds.min_z);
        writer.number(bounds.max_x);
        writer.number(bounds.max_y);
        writer.number(bounds.max_z);
        writer.number(asset.source_units_to_metres);
        write_resource(writer, graph, asset.mesh_resource_id);
        writer.array([&] {
            for (const auto& id : asset.lod_resource_ids)
                write_resource(writer, graph, id);
        });
        writer.array([&] {
            for (const auto& id : asset.material_resource_ids)
                write_resource(writer, graph, id);
        });
    });
    writer.flush();
    return hex_text(hash.digest());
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
