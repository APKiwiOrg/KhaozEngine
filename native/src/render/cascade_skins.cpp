#include "cascade_skins.hpp"

#include "buffer_limits.hpp"
#include "renderer_state.hpp"
#include "rest_vertex_layout.hpp"
#include "skin_pass.hpp"

#include <algorithm>
#include <cstddef>

namespace khaoz::render {
namespace {

constexpr std::string_view slot_set_name = "shadow.cascade-skinned";
constexpr std::array programs{slot_set_name, std::string_view{"shadow.cascade-skinned-dissolve"},
                              std::string_view{"shadow.cascade-skinned-dissolve-inverted"}};
constexpr std::array dynamic_slots{dynamic_uniform{0, 0}, dynamic_uniform{1, 0}};
constexpr auto cascade_floats = cascade_depth_slot_bytes / sizeof(float);

const frame_pipeline& skin_pipeline(const pass_context& context, shadow_cast_kind kind) {
    return context.pipeline({programs.at(caster_index(kind)), {}, dynamic_slots},
                            cascade_caster_pipeline(rest_streams, rest_attributes, gfx::cull_mode::front));
}

} // namespace

cascade_route skin_route(const packed_skin& skin) noexcept { return route_for(skin.kind, false); }

void cascade_skins::pack(const packed_skins& skins, const cascade_depth_image& cascades, uint32_t cascade_count,
                         bool fused) {
    slots_.assign(skins.skins.size() * cascade_count, {});
    packed_bytes_ = 0;
    auto slot = slots_.begin();
    for (uint32_t cascade = 0; cascade < cascade_count; ++cascade) {
        const auto lanes = std::span{cascades}.subspan(cascade * cascade_floats, cascade_floats);
        for (std::size_t index = 0; index < skins.skins.size(); ++index, ++slot) {
            const auto& skin = skins.skins[index];
            if (!skin.casts())
                continue;
            const auto& header = skins.headers[index].header;
            slot->light_transform = frame_multiply(header.model, lanes.first<16>(), fused);
            packed_bytes_ += static_cast<uint32_t>(offsetof(cascade_skin_slot, model));
            if (skin.kind == shadow_cast_kind::opaque)
                continue;
            slot->model = header.model;
            std::ranges::copy(lanes.subspan<16, 4>(), slot->render_origin.begin());
            slot->noise_scale = lanes[20];
            slot->dissolve = header.dissolve;
            slot->dissolve_complement = header.dissolve_complement;
            packed_bytes_ +=
                static_cast<uint32_t>(offsetof(cascade_skin_slot, tail) - offsetof(cascade_skin_slot, model));
        }
    }
}

void cascade_skins::prepare(pass_context& context, const cascade_depth_image& cascades, uint32_t cascade_count) {
    const auto& skins = context.frame.images.skins;
    slots_.clear();
    if (skins.caster_count == 0 || skins.deforms_on_cpu)
        return;
    pack(skins, cascades, cascade_count, context.frame.shadow.fused_transforms != 0);
    buffer_.reserve(context, slots_.size());
    for (const auto& skin : skins.skins) {
        if (!skin.casts())
            continue;
        if (auto& pipeline = pipelines_.at(caster_index(skin.kind)); pipeline == nullptr)
            pipeline = &skin_pipeline(context, skin.kind);
    }
    // The layouts of the three programs are equal, so a set made from one binds with all.
    const auto* any = *std::ranges::find_if(pipelines_, [](const auto* pipeline) { return pipeline != nullptr; });
    slot_set_ = context.targets.resource_set(
        slot_set_name, any->layout(0),
        std::array{gfx::resource_binding{buffer_.buffer().id(), 0, sizeof(cascade_skin_slot)}});
    palette_set_ = uploads_.posed.palette_set(context, any->layout(1));
}

void cascade_skins::upload_slots(pass_context& context) const {
    if (slots_.empty())
        return;
    upload(context.commands, buffer_.buffer(), slots_);
    // Managed counts what the programs read of a slot.
    add_bytes(context.result.skinned_upload_bytes, packed_bytes_);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS, std::as_bytes(std::span{slots_}));
}

uint32_t cascade_skins::draw_posed(pass_context& context, uint32_t cascade) const {
    if (slots_.empty())
        return 0;
    const auto& commands = context.commands;
    const auto& skins = context.frame.images.skins.skins;
    const auto first_slot = cascade * static_cast<uint32_t>(skins.size());
    const frame_pipeline* bound = nullptr;
    uint32_t draws = 0;
    for (uint32_t index = 0; index < skins.size(); ++index) {
        const auto& skin = skins[index];
        const auto mesh = context.renderer.assets.skinned_mesh_for_packet(skin.mesh_key);
        if (!skin.casts() || !mesh)
            continue;
        const auto* pipeline = pipelines_.at(caster_index(skin.kind));
        if (pipeline != bound)
            commands.set_pipeline(pipeline->pipeline());
        bound = pipeline;
        commands.set_resource_set(0, slot_set_, (first_slot + index) * cascade_depth_slot_bytes);
        commands.set_resource_set(1, palette_set_, index * skin_palette_bytes);
        draw_rest(commands, *mesh);
        count_skin_draw(context.result, *mesh);
        ++draws;
    }
    return draws;
}

uint32_t cascade_skins::draw_deformed(pass_context& context, const cascade_depth_routes& routes, cascade_route bound,
                                      uint32_t cascade) const {
    const auto& skins = context.frame.images.skins;
    if (!skins.deforms_on_cpu)
        return 0;
    const auto& commands = context.commands;
    uint32_t draws = 0;
    for (uint32_t index = 0; index < skins.skins.size(); ++index) {
        const auto& skin = skins.skins[index];
        const auto mesh = context.renderer.assets.skinned_mesh_for_packet(skin.mesh_key);
        if (!skin.casts() || !mesh)
            continue;
        if (const auto route = skin_route(skin); route != bound) {
            routes.bind(commands, route, cascade);
            bound = route;
        }
        uploads_.deformed.draw(commands, index, skin, *mesh);
        count_skin_draw(context.result, *mesh);
        ++draws;
    }
    return draws;
}

} // namespace khaoz::render
