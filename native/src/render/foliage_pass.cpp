#include "foliage_pass.hpp"

#include "ambient_occlusion_pass.hpp"
#include "foliage_vertex_layout.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <cstddef>
#include <span>
#include <string_view>

namespace khaoz::render {
namespace {

struct program_names {
    std::string_view still;
    std::string_view motion;
    std::string_view frame;
};

constexpr std::array<program_names, 4> names{{
    {"foliage.lit", "foliage.lit-motion", {}},
    {"foliage.opaque", "foliage.opaque-motion", "foliage.frame"},
    {"foliage.prepared-lit", "foliage.prepared-lit-motion", {}},
    {"foliage.prepared-opaque", "foliage.prepared-opaque-motion", "foliage.prepared-frame"},
}};
constexpr std::array slot_offset{dynamic_uniform{1, 0}};

constexpr std::size_t place(const foliage_batch_view& batch, const mesh_view& mesh) noexcept {
    return (batch.anchor == nullptr ? 0U : 2U) + (mesh.opaque_foliage ? 1U : 0U);
}

constexpr bool is_opaque(std::size_t program) noexcept { return program % 2 != 0; }

const frame_pipeline& foliage_pipeline(pass_context& context, std::size_t program) {
    const auto layout = opaque_layout(context);
    const auto& output = layout.key().output;
    const frame_outputs outputs{layout, layout.opaque_colors(), true};
    gfx::pipeline_desc desc{.streams = foliage_streams, .attributes = foliage_attributes};
    outputs.apply(desc);
    enable_depth(desc, gfx::compare::less_equal, true);
    auto& renderer = context.renderer;
    const auto& [still, motion, frame] = names.at(program);
    const auto material = is_opaque(program) ? gfx::layout_handle{} : renderer.rigid.layout(renderer.programs);
    return context.pipeline({output.motion ? motion : still, output.model_variant(), slot_offset}, desc, material);
}

// Visits the patches whose batch and mesh are still live until one answers true.
bool any_patch(const pass_context& context, std::span<const khaoz_render_foliage_draw> patches, const auto& visit) {
    auto& assets = context.renderer.assets;
    for (const auto& row : patches) {
        const auto batch = assets.foliage_for_packet(row.batch_key);
        if (batch.token == 0)
            continue;
        const auto& patch = batch.patches[row.patch];
        const auto mesh = assets.plant_mesh(patch.mesh_key);
        if (mesh && visit(row, batch, patch, *mesh))
            return true;
    }
    return false;
}

void each_patch(const pass_context& context, std::span<const khaoz_render_foliage_draw> patches, const auto& visit) {
    any_patch(context, patches, [&](const auto&... patch) {
        visit(patch...);
        return false;
    });
}

// Assets can leave after the frame was packed, and a frame that lost its last plant rolls no state.
bool holds_live(const pass_context& context, std::span<const khaoz_render_foliage_draw> patches) {
    return any_patch(context, patches, [](const auto&...) { return true; });
}

bool draws_foliage(const pass_context& context) { return holds_live(context, context.frame.images.foliage.draws); }

} // namespace

pass_access foliage_upload::access(const pass_context& context) const {
    return {.active = draws_foliage(context) || holds_live(context, context.frame.images.foliage.casters)};
}

gfx::resource_binding foliage_upload::slot_binding() const noexcept {
    return {slots_.buffer().id(), 0, static_cast<uint32_t>(sizeof(foliage_slot))};
}

void foliage_upload::prepare(pass_context& context) {
    const auto& images = context.frame.images.foliage;
    slots_.reserve(context, images.slots.size());
    casting_.clear();
    each_patch(context, images.casters,
               [&](const auto& row, const foliage_batch_view& batch, const auto&, const mesh_view& mesh) {
                   casting_.push_back({row, batch, mesh});
               });
}

void foliage_upload::record(record_context& context) {
    const auto& images = context.frame.images;
    // The whole buffer goes up, because D3D11 takes the slow path for a part of a constant buffer.
    image_.resize(slots_.capacity());
    std::ranges::copy(images.foliage.slots, image_.begin());
    const bool reads_history = images.has_motion && context.motion->reads_history();
    if (images.has_motion && !reads_history)
        for (auto& slot : std::span{image_}.first(images.foliage.slots.size()))
            repeat_submission(slot.uniforms);
    const auto claimed = take_batches(context);
    const auto bytes = std::as_bytes(std::span{image_});
    context.commands.update_buffer(slots_.buffer(), 0, bytes);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SLOTS, bytes);
    anchors_.keep(context);
    auto& stats = context.diagnostics.foliage.emplace();
    stats.uniform_upload_bytes = static_cast<uint32_t>(bytes.size());
    stats.instance_upload_bytes = claimed;
    stats.reads_history = reads_history ? 1U : 0U;
    context.diagnostics.foliage_shadow.caster_count = static_cast<uint32_t>(casting_.size());
}

uint64_t foliage_upload::take_batches(pass_context& context) {
    batches_ = &context.renderer.assets.foliage();
    uint64_t bytes = 0;
    const auto take = [&](const foliage_batch_view& batch) {
        anchors_.write(context, batch.anchor);
        const auto unclaimed = batches_->unclaimed_upload(batch.token);
        if (unclaimed == 0)
            return;
        claims_.push_back(batch.token);
        batches_->claim_upload(batch.token);
        bytes += unclaimed;
    };
    each_patch(context, context.frame.images.foliage.draws,
               [&](const auto&, const foliage_batch_view& batch, const auto&, const auto&) { take(batch); });
    for (const auto& patch : casting_)
        take(patch.batch);
    return bytes;
}

void foliage_upload::publish() noexcept {
    slots_.publish();
    anchors_.finish();
    claims_.clear();
    casting_.clear();
}

void foliage_upload::discard() noexcept {
    slots_.discard();
    anchors_.finish();
    for (const auto token : claims_)
        batches_->return_upload(token);
    claims_.clear();
    casting_.clear();
}

void reserve_foliage_pipelines(pass_context& context) {
    each_patch(context, context.frame.images.foliage.draws,
               [&](const auto&, const foliage_batch_view& batch, const auto&, const mesh_view& mesh) {
                   static_cast<void>(foliage_pipeline(context, place(batch, mesh)));
               });
}

pass_access foliage_pass::access(const pass_context& context) const {
    // The opaque pass runs in every frame and already requires the maps the foliage programs sample.
    const auto attachments = opaque_attachments(context);
    return {.reads = attachments, .writes = attachments, .active = draws_foliage(context)};
}

void foliage_pass::prepare(pass_context& context) {
    programs_ = {};
    framebuffer_ = opaque_framebuffer(context);
    const auto& patches = context.frame.images.foliage.draws;
    each_patch(context, patches, [&](const auto&, const foliage_batch_view& batch, const auto&, const mesh_view& mesh) {
        const auto index = place(batch, mesh);
        auto& used = programs_.at(index);
        if (used.pipeline != nullptr)
            return;
        used.pipeline = &foliage_pipeline(context, index);
        used.slots = context.targets.resource_set(names.at(index).still, used.pipeline->layout(1),
                                                  std::array{uploads_.slot_binding()});
        if (context.frame.images.has_motion)
            used.motion = context.targets.resource_set(names.at(index).motion, used.pipeline->layout(2),
                                                       std::array{buffers_.motion()->frame.binding()});
    });
}

void foliage_pass::bind_shared_rows(pass_context& context) {
    const auto row = [&](uint32_t slot) { return context.renderer.rigid.bindings().shared(slot); };
    for (std::size_t index = 0; index < programs_.size(); ++index)
        if (auto& used = programs_.at(index); used.pipeline != nullptr && is_opaque(index))
            used.frame =
                context.targets.resource_set(names.at(index).frame, used.pipeline->layout(0),
                                             std::array{row(0), row(1), row(2), row(7), row(8), row(9), row(10),
                                                        row(11), row(12), row(13), row(15), row(16), row(17)});
}

void foliage_pass::record(record_context& context) {
    const auto& commands = context.commands;
    auto& result = context.result;
    auto stats = context.diagnostics.foliage.value_or(khaoz_render_foliage_stats{});
    calls_.clear();
    commands.set_framebuffer(framebuffer_);
    const frame_pipeline* bound = nullptr;
    const auto& patches = context.frame.images.foliage.draws;
    each_patch(context, patches,
               [&](const khaoz_render_foliage_draw& row, const foliage_batch_view& batch,
                   const khaoz_assets_foliage_patch& patch, const mesh_view& mesh) {
                   const auto& used = programs_.at(place(batch, mesh));
                   const auto offset = row.uniform_slot * static_cast<uint32_t>(sizeof(foliage_slot));
                   if (used.pipeline != bound)
                       commands.set_pipeline(used.pipeline->pipeline());
                   bound = used.pipeline;
                   commands.set_resource_set(0, mesh.opaque_foliage ? used.frame : mesh.material_set);
                   commands.set_resource_set(1, used.slots, offset);
                   const bool motion = used.motion.id() != 0;
                   if (motion)
                       commands.set_resource_set(2, used.motion);
                   if (batch.anchor != nullptr)
                       commands.set_resource_set(motion ? 3 : 2, batch.anchor->set.borrow());
                   commands.set_vertex_buffer(0, mesh.vertices);
                   commands.set_vertex_buffer(1, batch.instances);
                   commands.set_index_buffer(mesh.indices, mesh.index_format);
                   commands.draw_indexed(mesh.index_count, row.instance_count, 0, 0, patch.first_instance);
                   ++result.recorded_draw_count;
                   ++result.scene_draw_count;
                   ++stats.patch_count;
                   stats.instance_count += row.instance_count;
                   stats.triangle_count += uint64_t{mesh.index_count / 3U} * row.instance_count;
                   calls_.push_back({.batch_key = row.batch_key,
                                     .patch = row.patch,
                                     .first_instance = patch.first_instance,
                                     .instance_count = row.instance_count,
                                     .index_count = mesh.index_count,
                                     .slot_offset = offset,
                                     .opaque = mesh.opaque_foliage ? 1U : 0U});
               });
    context.diagnostics.foliage = stats;
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CALLS, std::as_bytes(std::span{calls_}));
    ++result.recorded_pass_count;
}

} // namespace khaoz::render
