#include "cascade_foliage.hpp"

#include "cascade_depth_routes.hpp"
#include "foliage_pass.hpp"
#include "foliage_vertex_layout.hpp"
#include "renderer_state.hpp"
#include "shadow_caster_math.hpp"

#include <algorithm>
#include <cstddef>
#include <span>
#include <string_view>

namespace khaoz::render {
namespace {

constexpr std::array program_names{std::string_view{"foliage.cascade"}, std::string_view{"foliage.cascade-cutout"},
                                   std::string_view{"foliage.prepared-cascade"},
                                   std::string_view{"foliage.prepared-cascade-cutout"}};
constexpr std::array dynamic_slots{dynamic_uniform{0, 0}, dynamic_uniform{1, 0}};

std::size_t place(const casting_patch& item) noexcept {
    return (item.batch.anchor == nullptr ? 0U : 2U) + (item.mesh.cuts_out_shadow() ? 1U : 0U);
}

} // namespace

bool cascade_foliage::redraws() const noexcept { return holds_ || !uploads_.casting().empty(); }

void cascade_foliage::prepare(pass_context& context, const cascade_fits& fits, const cascade_depth_image& cascades) {
    const auto patches = uploads_.casting();
    casts_ = !patches.empty();
    calls_.clear();
    programs_ = {};
    if (!casts_)
        return;
    const auto& view = context.frame.view;
    for (uint32_t cascade = 0; cascade < fits.count; ++cascade) {
        volumes_.at(cascade) = frustum_planes{fits.matrices.at(cascade), near_plane::skipped};
        auto& slot = image_.at(cascade);
        const auto lanes = std::span{cascades}.subspan(cascade * (cascade_depth_slot_bytes / sizeof(float)));
        std::ranges::copy(lanes.first<16>(), slot.light_view_projection.begin());
        std::ranges::copy(view.view_projection, slot.camera_view_projection.begin());
        slot.render_origin = xyz(view.render_origin);
    }
    buffer_.reserve(context, image_.size());
    for (const auto& item : patches)
        use_program(context, item);
}

void cascade_foliage::use_program(pass_context& context, const casting_patch& item) {
    const auto index = place(item);
    auto& used = programs_.at(index);
    const bool cuts = item.mesh.cuts_out_shadow();
    if (used.pipeline == nullptr) {
        const auto name = program_names.at(index);
        used.pipeline = &context.pipeline({name, {}, dynamic_slots},
                                          cascade_caster_pipeline(foliage_streams, foliage_attributes,
                                                                  cuts ? gfx::cull_mode::none : gfx::cull_mode::front));
        used.cascades = context.targets.resource_set(
            name, used.pipeline->layout(0),
            std::array{gfx::resource_binding{buffer_.buffer().id(), 0, sizeof(foliage_cascade_slot)}});
        used.slots = context.targets.resource_set(name, used.pipeline->layout(1), std::array{uploads_.slot_binding()});
    }
    const auto albedo = item.mesh.albedo.id();
    if (cuts && !cutouts_.contains(albedo))
        cutouts_.emplace(albedo, context.renderer.gpu.create_set(
                                     used.pipeline->layout(2),
                                     std::array{gfx::resource_binding{albedo},
                                                gfx::resource_binding{context.renderer.rigid.linear_sampler().id()}}));
}

void cascade_foliage::upload_slots(pass_context& context) const {
    if (!casts_)
        return;
    const auto bytes = std::as_bytes(std::span{image_});
    context.commands.update_buffer(buffer_.buffer(), 0, bytes);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS, bytes);
}

void cascade_foliage::draw(pass_context& context, uint32_t cascade) {
    if (!casts_)
        return;
    const auto& commands = context.commands;
    const auto origin = xyz(context.frame.view.render_origin);
    auto& stats = context.diagnostics.foliage_shadow;
    const frame_pipeline* bound = nullptr;
    for (const auto& item : uploads_.casting()) {
        const auto& [row, batch, mesh] = item;
        const auto minimum = xyz(row.bounds_min);
        const auto maximum = xyz(row.bounds_max);
        if (!within_capture(minimum, maximum, context.frame.shadow_capture) ||
            !volumes_.at(cascade).intersects_box(minimum - origin, maximum - origin))
            continue;
        const bool cuts = mesh.cuts_out_shadow();
        const auto& used = programs_.at(place(item));
        const auto offset = row.uniform_slot * static_cast<uint32_t>(sizeof(foliage_slot));
        const auto first = item.patch().first_instance;
        // The solid program of anchored plants leaves the set of the cutouts empty.
        if (used.pipeline != bound)
            used.pipeline->bind(commands, {});
        bound = used.pipeline;
        commands.set_resource_set(0, used.cascades, cascade * cascade_depth_slot_bytes);
        commands.set_resource_set(1, used.slots, offset);
        if (cuts)
            commands.set_resource_set(2, cutouts_.at(mesh.albedo.id()).borrow());
        if (batch.anchor != nullptr)
            commands.set_resource_set(3, batch.anchor->set.borrow());
        commands.set_vertex_buffer(0, mesh.vertices);
        commands.set_vertex_buffer(1, batch.instances);
        commands.set_index_buffer(mesh.indices, mesh.index_format);
        commands.draw_indexed(mesh.index_count, row.instance_count, 0, 0, first);
        ++context.result.scene_draw_count;
        ++stats.cascade_draw_counts[cascade];
        stats.cascade_instance_count += row.instance_count;
        stats.cascade_triangle_count += uint64_t{mesh.index_count / 3U} * row.instance_count;
        calls_.push_back({.batch_key = row.batch_key,
                          .patch = row.patch,
                          .first_instance = first,
                          .instance_count = row.instance_count,
                          .index_count = mesh.index_count,
                          .slot_offset = offset,
                          .opaque = cuts ? 0U : 1U});
    }
}

void cascade_foliage::keep_calls(pass_context& context) const {
    if (casts_)
        context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS,
                                        std::as_bytes(std::span{calls_}));
}

void cascade_foliage::publish() noexcept {
    cutouts_.clear();
    holds_ = casts_;
    buffer_.publish();
}

void cascade_foliage::discard() noexcept {
    cutouts_.clear();
    buffer_.discard();
}

void cascade_foliage::abandon() noexcept {
    for (auto& [_, set] : cutouts_)
        set.abandon();
    buffer_.abandon();
}

} // namespace khaoz::render
