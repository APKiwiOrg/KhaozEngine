#include "point_shadow_skins.hpp"

#include "renderer_state.hpp"
#include "rest_vertex_layout.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

constexpr std::array programs{std::string_view{"shadow.point-skinned"},
                              std::string_view{"shadow.point-skinned-dissolve"},
                              std::string_view{"shadow.point-skinned-dissolve-inverted"}};
constexpr std::array dynamic_slots{dynamic_uniform{1, 0}, dynamic_uniform{2, 0}};

} // namespace

point_shadow_skins::storage::storage(gfx::device gpu, gfx::layout_handle layout, uint32_t count)
    : slots(count), buffer(gpu.create_buffer(count * sizeof(point_skin_slot), gfx::buffer_usage::uniform)),
      set(gpu.create_set(layout, std::array{gfx::resource_binding{buffer.borrow().id(), 0, sizeof(point_skin_slot)}})) {
}

void point_shadow_skins::ensure(renderer_state& renderer, frame_pipeline_cache& cache, gfx::layout_handle face_layout) {
    if (live_)
        return;
    for (std::size_t kind = 0; kind < programs.size(); ++kind)
        pipelines_[kind] =
            &cache.ensure(renderer.gpu, renderer.programs, renderer.resources, {programs[kind], {}, dynamic_slots},
                          point_caster_pipeline(rest_streams, rest_attributes), face_layout);
    // The layouts of the three programs are equal, so a set made from one binds with all.
    live_ = std::make_unique<storage>(renderer.gpu, pipelines_.front()->layout(1), 1);
}

point_shadow_skins::row point_shadow_skins::add_row(const pass_context& context, uint32_t light) {
    const auto& skins = context.frame.images.skins;
    const auto first = casters_.size();
    for (uint32_t index = 0; index < skins.skins.size(); ++index) {
        const auto lights = skins.lights_of(skins.skins[index]);
        if (std::ranges::find(lights, light) != lights.end())
            casters_.push_back(index);
    }
    return {first, casters_.size() - first};
}

void point_shadow_skins::prepare(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    slots_.clear();
    if (casters_.empty() || skins.deforms_on_cpu)
        return;
    slots_.resize(skins.skins.size());
    for (std::size_t index = 0; index < slots_.size(); ++index) {
        if (!skins.skins[index].casts())
            continue;
        const auto& header = skins.headers[index].header;
        slots_[index] = {header.model, header.dissolve, header.dissolve_complement};
    }
    const auto count = static_cast<uint32_t>(slots_.size());
    if (count > live_->slots) {
        if (count > UINT32_MAX / sizeof(point_skin_slot))
            throw std::length_error("The skinned point shadow casters exceed the GPU buffer size limit");
        pending_ = std::make_unique<storage>(context.renderer.gpu, pipelines_.front()->layout(1),
                                             std::max(count, live_->slots * 2));
    }
    palette_set_ = uploads_.posed.palette_set(context, pipelines_.front()->layout(2));
}

void point_shadow_skins::upload_slots(pass_context& context) const {
    if (slots_.empty())
        return;
    upload(context.commands, active().buffer.borrow(), slots_);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS, std::as_bytes(std::span{slots_}));
}

uint32_t point_shadow_skins::draw(const pass_context& context, row casters, const point_shadow_pipelines& rigid,
                                  gfx::graphics_set_binding face) const {
    const auto& commands = context.commands;
    const auto& skins = context.frame.images.skins;
    auto bound = shadow_cast_kind::none;
    uint32_t draws = 0;
    for (const auto index : std::span{casters_}.subspan(casters.first, casters.count)) {
        const auto& skin = skins.skins[index];
        const auto mesh = context.renderer.assets.skinned_mesh_for_packet(skin.mesh_key);
        if (!mesh)
            continue;
        const bool rebind = skin.kind != bound;
        bound = skin.kind;
        if (skins.deforms_on_cpu) {
            if (rebind)
                rigid.bind_caster(commands, skin.kind, face);
            uploads_.deformed.draw(commands, index, skin, *mesh);
        } else {
            if (rebind)
                pipelines_.at(caster_index(skin.kind))->bind(commands, std::array{face});
            commands.set_resource_set(1, active().set.borrow(), index * static_cast<uint32_t>(sizeof(point_skin_slot)));
            commands.set_resource_set(2, palette_set_, index * skin_palette_bytes);
            draw_rest(commands, *mesh);
        }
        ++draws;
    }
    return draws;
}

void point_shadow_skins::publish() noexcept {
    if (pending_)
        live_ = std::move(pending_);
}

void point_shadow_skins::abandon() noexcept {
    for (auto* item : {live_.get(), pending_.get()}) {
        if (item == nullptr)
            continue;
        item->set.abandon();
        item->buffer.abandon();
    }
}

} // namespace khaoz::render
