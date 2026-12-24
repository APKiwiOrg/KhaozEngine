#include "skinned_packer.hpp"

#include "frame_packet.hpp"
#include "point_caster_index.hpp"
#include "shadow_caster_math.hpp"

#include <algorithm>
#include <cstdint>

namespace khaoz::render {
namespace {

// A pose can carry vertices past the rest bounds. Managed grows the sphere by the same factor.
constexpr float pose_margin = 1.5F;

// The six planes of a cascade without the near one, because depth clamp keeps closer casters.
class cascade_planes {
  public:
    cascade_planes() = default;
    explicit cascade_planes(const cascade_matrix& matrix) noexcept {
        const auto column = [&](std::size_t lane) {
            return frame_vec4{matrix[lane], matrix[4 + lane], matrix[8 + lane], matrix[12 + lane]};
        };
        const auto x = column(0);
        const auto y = column(1);
        const auto z = column(2);
        const auto w = column(3);
        for (std::size_t lane = 0; lane < w.size(); ++lane) {
            planes_[0][lane] = w[lane] + x[lane];
            planes_[1][lane] = w[lane] - x[lane];
            planes_[2][lane] = w[lane] + y[lane];
            planes_[3][lane] = w[lane] - y[lane];
            planes_[4][lane] = w[lane] - z[lane];
        }
    }

    [[nodiscard]] bool intersects(frame_vec3 center, float radius) const noexcept {
        return std::ranges::none_of(planes_, [&](const frame_vec4& plane) {
            const float distance = plane[0] * center[0] + plane[1] * center[1] + plane[2] * center[2] + plane[3];
            if (!(distance < 0.0F))
                return false;
            const float scale = plane[0] * plane[0] + plane[1] * plane[1] + plane[2] * plane[2];
            return distance * distance > radius * radius * scale;
        });
    }

  private:
    std::array<frame_vec4, 5> planes_{};
};

skin_header pack_header(const khaoz_render_skinned_instance& row, float alpha_cutoff, frame_vec3 origin) noexcept {
    skin_header header{};
    std::ranges::copy(row.transform, header.model.begin());
    for (std::size_t axis = 0; axis < origin.size(); ++axis)
        header.model[12 + axis] -= origin[axis];
    std::ranges::copy(row.tint, header.tint.begin());
    header.spec_params = {row.specular, row.shininess, alpha_cutoff, 0.0F};
    header.dissolve_complement = row.dissolve_complement;
    if (dissolves(row)) {
        std::ranges::copy(row.dissolve_edge_color, header.emissive.begin());
        header.dissolve = row.dissolve;
        header.dissolve_edge_width = row.dissolve_edge_width;
    } else {
        std::ranges::copy(row.emissive, header.emissive.begin());
    }
    return header;
}

// The rigid programs read the lanes of the header with the complement last.
rigid_image as_instance(const skin_header& header) noexcept {
    return {header.model,
            header.tint,
            header.emissive,
            header.spec_params,
            header.dynamic,
            header.dissolve,
            header.dissolve_edge_width,
            header.dissolve_complement};
}

} // namespace

void packed_skins::collect_requests(const frame_packet& packet, std::span<const point_shadow_source> sources,
                                    bool atlas) {
    requests_.clear();
    for (const auto& source : sources)
        requests_.push_back(make_point_shadow_request(source, packet.view));
    std::ranges::sort(requests_, point_request_less);
    // A static light keeps a caster only while its atlas exists, and a dynamic one only while the budget lasts.
    auto budget = packet.point_shadow.dynamic_budget;
    std::erase_if(requests_, [&](const point_shadow_request& request) {
        if (request.is_static())
            return !atlas;
        if (budget == 0)
            return true;
        --budget;
        return false;
    });
}

void packed_skins::find_lights(packed_skin& skin) {
    skin.first_light = static_cast<uint32_t>(lights.size());
    for (const auto& request : requests_)
        if (touches_point_shell(skin.sphere, request.absolute))
            lights.push_back(request.source->index);
    skin.light_count = static_cast<uint32_t>(lights.size()) - skin.first_light;
}

void packed_skins::deform(const packed_skin& skin, const rest_pose& rest) {
    if (const auto vertex = rest.first_unposable(); vertex && !unposable)
        unposable = unposable_skin{skin.mesh_key, *vertex};
    if (unposable)
        return;
    const auto end = std::size_t{skin.first_vertex} + skin.vertex_count;
    if (vertices.size() < end)
        vertices.resize(end);
    deform_skin(rest, std::span{bones}.subspan(skin.first_bone, skin.bone_count), fused_transforms,
                std::span{vertices}.subspan(skin.first_vertex, skin.vertex_count));
}

void packed_skins::pack(const frame_packet& packet, std::span<const point_shadow_source> requests,
                        const skin_scene& scene) {
    skins.clear();
    bones.clear();
    headers.clear();
    instances.clear();
    unposable.reset();
    lights.clear();
    live_count = 0;
    caster_count = 0;
    drawn_count = 0;
    culled_count = 0;
    deforms_on_cpu = packet.skinning.cpu_skinning != 0;
    fused_transforms = packet.skinning.fused_transforms != 0;
    const auto count = skinned_row_count(packet.skins);
    if (count == 0) {
        vertices.clear();
        return;
    }

    collect_requests(packet, requests, scene.point_atlas);
    std::array<cascade_planes, KHAOZ_RENDER_MAX_CASCADES> planes{};
    const auto cascades = std::span{planes}.first(scene.cascades.count);
    for (std::size_t cascade = 0; cascade < cascades.size(); ++cascade)
        cascades[cascade] = cascade_planes{scene.cascades.matrices[cascade]};
    const auto origin = xyz(packet.view.render_origin);
    uint32_t vertex_count = 0;

    for (std::size_t index = 0; index < count; ++index) {
        const auto row = skinned_row(packet.skins, index);
        const auto mesh = scene.meshes(row.mesh_key);
        if (!mesh)
            continue;
        ++live_count;
        const bool shadow_only = (row.flags & KHAOZ_RENDER_RIGID_SHADOW_ONLY) != 0;
        packed_skin skin{.mesh_key = row.mesh_key,
                         .motion_key = row.motion_key,
                         .kind = cast_kind(row),
                         .dissolving = dissolves(row)};
        skin.main_pass = !shadow_only && (row.flags & KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED) == 0;
        drawn_count += static_cast<uint32_t>(skin.main_pass);
        culled_count += static_cast<uint32_t>(!shadow_only && !skin.main_pass);
        skin.sphere = world_sphere(mesh->bounds, row.transform, fused_transforms);
        skin.sphere.radius *= pose_margin;
        if (skin.casts()) {
            const auto center = skin.sphere.center - origin;
            for (std::size_t cascade = 0; cascade < cascades.size(); ++cascade)
                if (cascades[cascade].intersects(center, skin.sphere.radius))
                    skin.cascades |= static_cast<uint8_t>(1U << cascade);
            find_lights(skin);
        }
        if (!skin.main_pass && skin.cascades == 0 && skin.light_count == 0)
            continue;

        caster_count += static_cast<uint32_t>(skin.casts());
        skin.first_bone = static_cast<uint32_t>(bones.size());
        skin.bone_count = row.bone_count;
        bones.resize(bones.size() + row.bone_count);
        const auto source = packet.bone_palette.subspan(row.first_bone * sizeof(khaoz_render_bone_matrix),
                                                        row.bone_count * sizeof(khaoz_render_bone_matrix));
        std::ranges::copy(source, std::as_writable_bytes(std::span{bones}.subspan(skin.first_bone)).begin());
        const auto header = pack_header(row, mesh->alpha_cutoff, origin);
        if (deforms_on_cpu) {
            instances.push_back(as_instance(header));
            skin.first_vertex = vertex_count;
            skin.vertex_count = static_cast<uint32_t>(mesh->rest->vertices().size());
            vertex_count += skin.vertex_count;
            deform(skin, *mesh->rest);
        } else {
            headers.push_back({header});
        }
        skins.push_back(skin);
    }
    // Shrinks only here, so a warm stream is written once and never cleared.
    vertices.resize(unposable ? 0 : vertex_count);
}

} // namespace khaoz::render
