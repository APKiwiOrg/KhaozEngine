#include "map_window_product.hpp"

#include "worlddata/map/effective_children.hpp"
#include "worlddata/map/folder_check_facts.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/refusal_record.hpp"
#include "worlddata/map/roof_evaluation.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_effective_input.hpp"
#include "worlddata/map/scene_merge.hpp"
#include "worlddata/map/surface_patch.hpp"
#include "worlddata/map/terrain_window.hpp"
#include "worlddata/map/water_scoped.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <bit>
#include <cmath>
#include <iterator>
#include <map>
#include <set>
#include <span>
#include <sstream>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::test_folder {
namespace {

std::string digest_of(const check::fact_values& values) { return hex_text(values.digest()); }

std::string patch_text(patch_key_view key) {
    return std::string(key.surface_id)
        .append(" ")
        .append(std::to_string(key.slot_x))
        .append(" ")
        .append(std::to_string(key.slot_z));
}

std::array<float, 5> along(float from, float to) {
    return {from, std::nextafter(from, to), (from + to) / 2, std::nextafter(to, from), to};
}

template <typename... Parts> std::string joined(const Parts&... parts) {
    std::ostringstream out;
    ((out << parts << ' '), ...);
    return out.str();
}

class product_writer {
  public:
    product_writer(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                   const scene_scope& scope, const scene_acquisition_result& answer)
        : manifest_(manifest), source_(source), scope_(scope), answer_(answer), scene_(*answer.scene) {}

    window_product write() {
        objects();
        view();
        witness();
        points();
        triangles();
        water();
        chunks();
        storeys();
        return std::move(product_);
    }

  private:
    void count(compared kind, std::size_t many = 1) { product_.counts.at(static_cast<std::size_t>(kind)) += many; }
    template <typename... Parts> void line(const Parts&... parts) { product_.lines.push_back(joined(parts...)); }

    /// Every effective object, where it stands, on what and under which roof.
    void objects() {
        const auto demand = discover_scene(manifest_, source_, scope_);
        REQUIRE(demand.status == scene_status::ready);
        auto merged = merge_scene_owners(source_, demand.owners);
        REQUIRE(std::holds_alternative<scene_merge_result>(merged));
        scene_native_work work;
        auto native = acquire_scene_native(
            source_->ground(), *source_->root(), demand.native_patches, {scope_.surfaces.limits, 1000}, work, nullptr,
            nullptr, nullptr, {demand.windows, false, source_.get(), demand.native_surfaces, demand.footprints});
        REQUIRE(std::holds_alternative<scene_native_input>(native));
        const auto input =
            make_scene_effective_input(source_, std::get<scene_merge_result>(std::move(merged)),
                                       std::get<scene_native_input>(std::move(native)), demand.native_surfaces, true);
        for (const auto& storey : effective_rows_or_empty(input.enumeration.authored.storeys))
            storey_names_.emplace(storey.id, storey.name);
        const auto children = enumerate_effective_children(source_->root(), source_->assets_owner(), input.enumeration);
        REQUIRE(std::holds_alternative<std::shared_ptr<const effective_enumeration>>(children));
        const std::shared_ptr<const effective_product> product(std::shared_ptr<const void>(), &scene_.product());
        folder_budget budget;
        conversion::conversion_memory memory(budget);
        check::fact_list facts(memory);
        const check::outline_moves no_moves;
        const khaoz::fp::FpScope fp;
        check::add_products(facts, {product, {}, {}, std::get<std::shared_ptr<const effective_enumeration>>(children)},
                            {no_moves, false}, fp);
        line("roofs, lights and markers", scene_.product().annotation_digest());
        for (const auto& fact : facts.rows()) {
            std::string name(fact.name);
            std::ranges::replace(name, '\n', ' ');
            if (fact.name.find("\nStorey") == std::string_view::npos)
                line(name, hex_text(fact.digest));
        }
        count(compared::seat, scene_.product().seating().supports.size());
        count(compared::light, scene_.product().annotations().lights.size());
        count(compared::roof, scene_.product().building_intent().compact_links.size());
    }

    void view() {
        const auto view = scene_.surface_view();
        line("view", static_cast<int>(view.status), view.scope_digest, view.has_effective_context);
        for (const auto& surface : view.surfaces)
            line("surface", surface.ground.id);
        for (const auto& read : view.reads) {
            line("patch", patch_text(read.key), static_cast<int>(read.status), read.digest, read.aside);
            count(compared::patch, read.status == surface_patch_status::present ? 1 : 0);
        }
        for (const auto& empty : view.known_empty)
            line("empty", empty.surface_id, empty.slots.min_x, empty.slots.min_z, empty.slots.max_x, empty.slots.max_z);
        for (const auto& row : view.unavailable)
            line("unavailable", row.what, patch_text(row.key), static_cast<int>(row.status));
        for (const auto& row : view.records) {
            const auto* record = view.record(row.reference).record;
            REQUIRE(record != nullptr);
            const auto digest = surface_record_digest(row.reference.anchor, *record);
            REQUIRE(std::holds_alternative<digest256>(digest));
            check::fact_values pose;
            if (row.pose)
                pose.add(row.pose->x).add(row.pose->y).add(row.pose->z).add(row.pose->yaw_radians).add(row.pose->scale);
            line(record_type_name(record->value), row.reference.id, patch_text(row.reference.anchor),
                 hex_text(std::get<digest256>(digest)), digest_of(pose));
            count(compared::room, std::holds_alternative<space_record>(record->value) ? 1 : 0);
            count(compared::ring, std::holds_alternative<prism_domain>(record->value) ? 1 : 0);
            count(compared::wall, std::holds_alternative<wall_strip>(record->value) ? 1 : 0);
            count(compared::link, std::holds_alternative<vertical_link>(record->value) ? 1 : 0);
        }
    }

    void witness() {
        const auto rows = [&](std::string_view name, const std::vector<scene_resource_identity>& keys) {
            for (const auto& key : keys)
                line(name, key.kind, key.id);
        };
        const auto& witness = answer_.witness;
        line("witness", witness.scope_digest, witness.complete_for_scope);
        rows("required", witness.required);
        rows("present", witness.present);
        rows("known empty", witness.known_empty);
        rows("not there", witness.unavailable);
    }

    void points() {
        auto found = points_of(scene_, scope_.surfaces);
        std::ranges::move(found.lines, std::back_inserter(product_.lines));
        constexpr auto kind = static_cast<std::size_t>(compared::point_in_room);
        product_.counts.at(kind) += found.counts.at(kind);
    }

    /// The ground that is drawn and walked on.
    void triangles() {
        const auto input =
            prepare_terrain_window(scene_.surface_view(), scene_.product().paint_regions(), scene_.limits());
        if (const auto* error = std::get_if<refusal>(&input)) {
            line("no triangles", whole_text(*error));
            return;
        }
        const auto model = mesh_terrain_window(std::get<terrain_window_input>(input));
        if (const auto* error = std::get_if<refusal>(&model)) {
            line("no triangles", whole_text(*error));
            return;
        }
        const auto& mesh = std::get<terrain_window_mesh>(model);
        for (const auto& part : mesh.parts) {
            check::fact_values values;
            for (const auto& vertex : std::span(mesh.mesh.vertices).subspan(part.vertex_first, part.vertex_count))
                values.add(vertex.position.x)
                    .add(vertex.position.y)
                    .add(vertex.position.z)
                    .add(vertex.normal.x)
                    .add(vertex.normal.y)
                    .add(vertex.normal.z)
                    .add(vertex.blend);
            for (const auto index : std::span(mesh.mesh.indices).subspan(3 * part.face_first, 3 * part.face_count))
                values.add(index);
            for (const auto& row : std::span(mesh.mesh.triangles).subspan(part.face_first, part.face_count))
                values.add(row.face.owner).add(row.face.primitive).add(row.underlay).add(row.overlay);
            line("ground", part.sheet.owner, part.anchor.x, part.anchor.y, part.anchor.z, part.vertex_count,
                 part.face_count, digest_of(values));
        }
        count(compared::triangle, mesh.mesh.triangles.size());
    }

    void water() {
        if ((static_cast<unsigned>(scope_.channels) & static_cast<unsigned>(scene_channels::water)) == 0 ||
            !scene_.product().annotations().water)
            return;
        const auto made = compile_water_scoped(
            manifest_, scene_, std::make_shared<const scene_witness>(answer_.witness), {.scope = scope_});
        line("water", static_cast<int>(made.status), made.candidates, made.pair_checks);
        for (const auto* error : {&made.finding, &made.capacity})
            if (*error)
                line("water refused", whole_text(**error));
        const khaoz::fp::FpScope fp;
        for (const auto at : made.visible) {
            const auto& cell = made.acquired[at];
            line("water", cell.key.body, cell.key.space, cell.key.fragment, cell.key.address.x, cell.key.address.z,
                 cell.regions.size(), hex_text(water_resource_digest(fp, cell)));
        }
        count(compared::water, made.visible.size());
    }

    /// The density of every chunk of plants that the window chose.
    void chunks() {
        if (scene_.foliage() == nullptr)
            return;
        for (const auto& layer : scene_.foliage()->layers) {
            const auto& raster = *layer.description;
            line("layer", raster.id, raster.support.id, raster.width, raster.depth, raster.rules.size());
            REQUIRE(layer.advertised.size() == layer.densities.size());
            for (std::size_t at = 0; at < layer.advertised.size(); ++at) {
                const auto& named = *layer.advertised[at];
                const auto& read = filled(layer.densities[at].chunk);
                line("chunk", raster.id, named.key.x, named.key.z, hex_text(named.sha256), read.key.x, read.key.z,
                     hex_text(sha256(read.values)));
            }
            count(compared::chunk, layer.advertised.size());
        }
    }

    void storeys() {
        std::set<std::string_view, ordinal_less> named;
        for (const auto& row : scene_.patches())
            for (const auto& record : row.patch->data().records)
                if (const auto* ring = std::get_if<prism_domain>(&record.value); ring != nullptr && ring->storey_id)
                    named.insert(*ring->storey_id);
        // A storey out of a building stands in its file, and no list of the map has its name.
        const auto name_of_storey = [&](std::string_view id) {
            const auto found = storey_names_.find(std::string(id));
            return found != storey_names_.end() ? found->second : std::string("in its building");
        };
        std::vector<std::string> rows;
        for (const auto& storey : scene_.surface_view().building.storeys)
            if (!source_->storeys() || named.contains(storey.id))
                rows.push_back(std::string("storey ")
                                   .append(storey.id)
                                   .append(" called ")
                                   .append(name_of_storey(storey.id))
                                   .append(" of ")
                                   .append(storey.instance.value_or("the map"))
                                   .append(" ")
                                   .append(std::to_string(storey.version)));
        std::ranges::sort(rows);
        count(compared::storey, rows.size());
        product_.lines.insert(product_.lines.end(), rows.begin(), rows.end());
    }

    const scene_manifest& manifest_;
    const std::shared_ptr<const scene_source>& source_;
    const scene_scope& scope_;
    const scene_acquisition_result& answer_;
    const scoped_scene& scene_;
    std::map<std::string, std::string> storey_names_;
    window_product product_;
};

} // namespace

std::string whole_text(const refusal& error) {
    std::string text("reason ");
    text.append(std::to_string(static_cast<int>(error.reason)));
    for (const auto part :
         {error.operation().view(), error.field_path().view(), error.entity_id().view(), error.budget().view()})
        text.append(" ").append(part);
    return text.append(" ").append(digest_of(check::fact_values{}.add(refusal_record(error))));
}

window_product product_of(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                          const scene_scope& scope, const scene_acquisition_result& answer) {
    REQUIRE(answer.scene);
    return product_writer(manifest, source, scope, answer).write();
}

window_product points_of(const scoped_scene& scene, const space_scope& window) {
    window_product found;
    auto& lines = found.lines;
    auto& in_rooms = found.counts.at(static_cast<std::size_t>(compared::point_in_room));
    const auto view = scene.surface_view();
    const auto prepared = roof_evaluation_buffer::prepare({view, scene.product().roofs().intent, {}, true, false});
    lines.push_back(joined("rooms", static_cast<int>(prepared.status())));
    if (!prepared.buffer)
        return found;
    roof_evaluation_scratch scratch(*prepared.buffer);
    for (const float x : along(window.minimum.x, window.maximum.x))
        for (const float z : along(window.minimum.z, window.maximum.z))
            for (const float y : {-1.0F, 1.0F, 2.0F, 4.0F, 8.0F}) {
                const auto given = prepared.buffer->evaluate({window.frame, x, y, z}, roof_mode::automatic, scratch);
                check::fact_values roofs;
                for (const auto& row : given.rows)
                    roofs.add(row.roof)
                        .add(row.colour_visible)
                        .add(row.cast_shadows)
                        .add(row.camera_boom_blocks)
                        .add(row.sky_picking_blocks);
                lines.push_back(joined("point", x, y, z, static_cast<int>(given.status),
                                       given.space.value_or("outside"), digest_of(roofs)));
                in_rooms += given.space ? 1 : 0;
            }
    return found;
}

std::string difference(const std::vector<std::string>& left, const std::vector<std::string>& right) {
    if (left == right)
        return {};
    const std::set<std::string_view> a(left.begin(), left.end()), b(right.begin(), right.end());
    std::string out;
    for (const bool of_left : {true, false})
        for (const auto& line : of_left ? left : right)
            if (!(of_left ? b : a).contains(line) && out.size() < 1200)
                out.append(of_left ? "- " : "+ ").append(line).append("\n");
    if (!out.empty())
        return out;
    const auto first = std::ranges::mismatch(left, right);
    return out.append("line ")
        .append(std::to_string(first.in1 - left.begin()))
        .append(" has another place:\n- ")
        .append(first.in1 != left.end() ? *first.in1 : "the end")
        .append("\n+ ")
        .append(first.in2 != right.end() ? *first.in2 : "the end");
}

} // namespace khaoz::worlddata::map::test_folder
