#include "water_cell_publish.hpp"

#include "water_cell_union.hpp"

#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint32_t max_vertices = 1'048'576;

struct group_key {
    std::string_view space;
    std::string_view fragment;
};

struct group_order {
    bool operator()(const group_key& a, const group_key& b) const noexcept {
        if (const auto order = ordinal_compare(a.space, b.space); order != 0)
            return order < 0;
        return ordinal_compare(a.fragment, b.fragment) < 0;
    }
};

using kinds = std::map<water_region_kind, std::vector<const water_region*>>;

} // namespace

void publish_water_cell(const fp::FpScope& fp, const water_body_geometry& body,
                        const water_cell_publication& publication, water_pair_budget& pairs, std::uint32_t& vertices,
                        scene_acquisition_admission::workspace& preparation, water_cell_sink sink) {
    std::map<group_key, kinds, group_order> groups;
    for (const auto& row : body.regions.regions) {
        preparation.reserve(96);
        groups[{row.space, row.fragment ? std::string_view(row.fragment->id) : std::string_view{}}][row.kind].push_back(
            &row);
    }
    const auto& box = publication.extent;
    for (const auto& [key, layers] : groups) {
        preparation.reserve(water_cell_storage::cell_bytes);
        const auto tag = [&](std::string_view word) { return publication.storage.text(word, publication.scope); };
        water_resource_cell cell{
            {tag(body.body->id), tag(key.space), tag(key.fragment), publication.address, tag(publication.policy)},
            body.level,
            tag(body.medium->key),
            body.medium->wade_speed_scale,
            tag(body.body->render_material),
            {},
            {},
            {box.minimum.x.to_double(fp), body.level, box.minimum.z.to_double(fp), box.maximum.x.to_double(fp),
             body.level, box.maximum.z.to_double(fp)}};
        preparation.reserve(water_cell_storage::region_bytes * layers.size());
        cell.regions.reserve(layers.size());
        for (const auto& [kind, rows] : layers) {
            std::size_t count = 0;
            for (const auto* region : rows)
                count += region->triangles.size();
            auto input_work = preparation.subscope();
            input_work.reserve(144U * count);
            std::vector<surface_triangle> triangles;
            triangles.reserve(count);
            for (const auto* region : rows)
                triangles.insert(triangles.end(), region->triangles.begin(), region->triangles.end());
            auto merged = union_water_cell(fp, triangles, body.level, pairs,
                                           static_cast<std::int32_t>(max_vertices - vertices), &preparation);
            vertices += 3U * static_cast<std::uint32_t>(merged.size());
            const auto& fragment = rows.front()->fragment;
            cell.regions.push_back({kind, std::move(merged),
                                    fragment ? publication.storage.fragment(*fragment, publication.scope) : nullptr});
        }
        sink.accept(sink.owner, std::move(cell));
    }
}

} // namespace khaoz::worlddata::map
