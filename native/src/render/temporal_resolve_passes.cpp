#include "temporal_resolve_passes.hpp"

#include "directional_shadow_pass.hpp"
#include "p4_post_chain.hpp"
#include "refused_creation.hpp"
#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

using enum frame_target;
using binding = gfx::resource_binding;
using enum gfx::pixel_format;
using enum gfx::texture_usage;

constexpr std::string_view opaque_image = "temporal.opaque";
constexpr std::string_view outline_set = "post.edgeTemporal";
constexpr std::string_view resolve_set = "temporal.resolve";
constexpr std::string_view depth_store_set = "temporal.depth-store";
constexpr std::string_view debug_mode_set = "temporal.debug.mode";
constexpr std::array replays{count_replay, debug_replay};
constexpr std::array count_colors{gfx::color_attachment{count_grid_format}};
constexpr std::array split_images{std::string_view{"temporal.split.prepared"},
                                  std::string_view{"temporal.split.surface"},
                                  std::string_view{"temporal.split.expected"}, std::string_view{"temporal.split.edge"}};
constexpr std::array split_formats{rgba16_float, rgba16_float, r32_float, r32_float};

constexpr std::array scene_color{recording_target{color}};
constexpr std::array opaque_write{temporal_opaque};
constexpr std::array outline_reads{recording_target{color}, recording_target{normal}, recording_target{depth_color},
                                   temporal_opaque};
constexpr std::array outline_writes{recording_target{ping_a}, recording_target{ping_b}};
constexpr std::array history_write{resolved_history};

bool lifts_outline(const pass_context& context) noexcept {
    return context.frame.temporal.resolve() && (context.frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
}

gfx::texture_desc internal_image(const pass_context& context, gfx::pixel_format format) {
    const auto& key = context.targets.layout().key();
    return {key.width, key.height, format, render_target | sampled};
}

// A replayed set names the images its frame resolved from, which a later frame can replace.
void release_replay(pass_resources& scratch, const resolve_replay& again) {
    scratch.release_sets(again.display);
    scratch.release_sets(again.fine);
    if (again.shows_view)
        scratch.release_sets(debug_mode_set);
}

} // namespace

bool resolves_fine(const pass_context& context) noexcept {
    return context.frame.temporal.resolve() && context.temporal->history_detail == KHAOZ_RENDER_HISTORY_FINE;
}

pass_access temporal_uniform_upload::access(const pass_context& context) const {
    return {.active = context.frame.temporal.resolve()};
}

void temporal_uniform_upload::prepare(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    resolve.ensure(gpu);
    depth_store.ensure(gpu);
    visibility.ensure(gpu);
    if (shows_resolve(context.frame))
        debug_mode.ensure(gpu);
}

void temporal_uniform_upload::record(pass_context& context) {
    const auto& packed = context.frame.images.temporal_resolve;
    const auto images = recorded_uniforms(packed, context.temporal->history_valid != 0, context.history->visibility());
    upload(context.commands, resolve.buffer(), images.resolve);
    upload(context.commands, depth_store.buffer(), packed.depth_store);
    upload(context.commands, visibility.buffer(), images.visibility);
    if (shows_resolve(context.frame)) {
        const auto mode = static_cast<float>(context.frame.temporal.primary.diagnostics.debug_mode);
        upload(context.commands, debug_mode.buffer(), std::array{mode, 0.0F, 0.0F, 0.0F});
    }
}

void temporal_uniform_upload::abandon() noexcept {
    resolve.abandon();
    depth_store.abandon();
    visibility.abandon();
    debug_mode.abandon();
}

pass_access temporal_opaque_copy::access(const pass_context& context) const {
    return {scene_color, opaque_write, context.frame.temporal.resolve()};
}

void temporal_opaque_copy::prepare(pass_context& context) {
    copy_ = context.history->scratch().ensure_image(
        opaque_image, internal_image(context, context.targets.layout().key().output.color));
}

void temporal_opaque_copy::record(pass_context& context) {
    const auto& key = context.targets.layout().key();
    const gfx::texture_copy base_level{key.width, key.height};
    context.commands.copy_texture(context.targets.texture(color), copy_, &base_level);
    ++context.result.recorded_pass_count;
}

pass_access temporal_outline_inputs::access(const pass_context& context) const {
    return {outline_reads, outline_writes, lifts_outline(context)};
}

void temporal_outline_inputs::prepare(pass_context& context) {
    auto& targets = context.targets;
    auto& scratch = context.history->scratch();
    const frame_outputs outputs{targets.layout(), std::array{ping_a, ping_b}, false};
    pipeline_ = &context.pipeline({outline_set, {}}, post_pipeline(outputs));
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(ping_a), targets.attachment(ping_b)});
    set_ = scratch.resource_set(outline_set, pipeline_->layout(0),
                                std::array{binding{targets.texture(color).id()}, binding{targets.texture(normal).id()},
                                           binding{targets.texture(depth_color).id()},
                                           binding{context.renderer.rigid.point_sampler().id()},
                                           uniforms_.edge.binding(), binding{scratch.image(opaque_image).id()}});
}

void temporal_outline_inputs::record(pass_context& context) {
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

pass_access temporal_resolve_pass::access(const pass_context& context) const {
    static constexpr std::array plain{recording_target{color}, temporal_opaque, recording_target{depth_color},
                                      recording_target{motion}, recording_target{lit_visibility}};
    static constexpr std::array outlined{recording_target{ping_a}, recording_target{ping_b},
                                         recording_target{depth_color}, recording_target{motion},
                                         recording_target{lit_visibility}};
    const auto reads = lifts_outline(context) ? std::span{outlined} : std::span{plain};
    return {reads.first(context.targets.layout().key().output.lit_visibility ? 5 : 4), history_write,
            context.frame.temporal.resolve()};
}

bool temporal_resolve_pass::current_visibility_lit(const pass_context& context) const noexcept {
    constexpr std::size_t strength_lane = 65;
    if (!context.targets.layout().key().output.lit_visibility)
        return true;
    return shadows_ == nullptr || !has_directional_shadow(context.frame.shadow) ||
           shadows_->receivers()[strength_lane] <= 0.0F;
}

resolve_evaluation temporal_resolve_pass::evaluate(pass_context& context, const scene_inputs& inputs,
                                                   bool certified) const {
    const auto& read = context.history->read();
    return {{binding{inputs.color.id()}, binding{inputs.opaque.id()}, binding{inputs.depth.id()},
             binding{inputs.motion.id()}, binding{read.depth.borrow().id()}, binding{read.color.borrow().id()},
             binding{read.confidence.borrow().id()}, binding{clamp_.borrow().id()}, uniforms_.resolve.binding(),
             binding{inputs.visibility.id()}, binding{read.visibility.borrow().id()}, uniforms_.visibility.binding()},
            certified};
}

temporal_resolve_pass::scene_inputs temporal_resolve_pass::ensure_shared(pass_context& context) {
    const auto gpu = context.renderer.gpu;
    auto& targets = context.targets;
    if (clamp_.borrow().id() == 0)
        clamp_ = gpu.create_sampler({gfx::sampler_filter::linear});
    uniforms_.prepare(context);
    const auto& output = targets.layout().key().output;
    visibility_ = output.lit_visibility ? targets.texture(lit_visibility) : context.history->lit_visibility(gpu);
    const auto opaque = context.history->scratch().ensure_image(opaque_image, internal_image(context, output.color));
    const bool outline = lifts_outline(context);
    return {outline ? targets.attachment(ping_a) : targets.texture(color),
            outline ? targets.attachment(ping_b) : opaque, targets.texture(depth_color), targets.texture(motion),
            visibility_};
}

std::optional<khaoz_render_history_detail_failure> temporal_resolve_pass::reserve(pass_context& context) {
    if (!resolves_fine(context))
        return std::nullopt;
    // Display history resolves with these too, so a refusal here refuses the record.
    const auto inputs = ensure_shared(context);
    const auto refusal = refused_creation([&] {
        fine_.create(context, {inputs.depth, inputs.motion, inputs.visibility, binding{clamp_.borrow().id()},
                               uniforms_.depth_store.binding()});
        // One Fine program serves every certificate, because a certified one could round the stored detail differently.
        evaluation_ = evaluate(context, inputs, false);
        fine_.bind(context, evaluation_.bindings());
        // Every Fine program reflects set layouts of its own, so its sets are Fine's to lose, whatever they name.
        for (const auto& again : replays)
            if (again.runs(context.frame))
                static_cast<void>(replay(context, again));
    });
    if (!refusal)
        return std::nullopt;
    return khaoz_render_history_detail_failure{refusal->status, refusal->reason, refusal->gpu_reason};
}

void temporal_resolve_pass::prepare(pass_context& context) {
    auto& history = *context.history;
    const auto inputs = ensure_shared(context);
    visibility_lit_ = current_visibility_lit(context);
    auto& scratch = history.scratch();
    if (!lifts_outline(context))
        scratch.release_sets(outline_set);
    for (const auto& again : replays)
        if (!again.runs(context.frame))
            release_replay(scratch, again);
    // The reserved Fine draws already bind this frame.
    if (resolves_fine(context))
        return;
    evaluation_ = evaluate(context, inputs, visibility_lit_ && history.visibility().fully_lit);
    if (context.frame.temporal_resolve.entry == KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT) {
        scratch.release_sets(resolve_set);
        scratch.release_sets(depth_store_set);
        prepare_split(context, inputs);
        return;
    }
    for (const auto name : split_images)
        scratch.release_image(name);
    prepare_fused(context, inputs);
}

void temporal_resolve_pass::prepare_split(pass_context& context, const scene_inputs& inputs) {
    auto& history = *context.history;
    auto& scratch = history.scratch();
    std::array<gfx::texture_handle, split_images.size() + 1> prepared{};
    for (std::size_t i = 0; i < split_images.size(); ++i)
        prepared[i] = scratch.ensure_image(split_images[i], internal_image(context, split_formats[i]));
    prepared.back() = history.write().depth.borrow();

    const binding clamp{clamp_.borrow().id()};
    const auto resolve = uniforms_.resolve.binding();
    const auto first_colors =
        color_attachments(std::array{rgba16_float, rgba16_float, r32_float, r32_float, r32_float});
    const auto& first = context.pipeline({"temporal.prepare", {}}, fullscreen_pipeline(first_colors));
    draws_[0] = {
        &first,
        scratch.framebuffer(prepared),
        {scratch.resource_set("temporal.prepare", first.layout(0),
                              std::array{binding{inputs.color.id()}, binding{inputs.opaque.id()},
                                         binding{inputs.depth.id()}, binding{inputs.motion.id()}, clamp, resolve})}};

    const auto history_colors = color_attachments(std::array{rgba16_float, rgba16_float});
    const std::string_view program =
        context.frame.images.temporal_resolve.upscales() ? "temporal.accumulate" : "temporal.accumulate-display";
    const auto& second = context.pipeline({program, evaluation_.variant()}, fullscreen_pipeline(history_colors));
    const std::array bindings{binding{inputs.color.id()},
                              binding{inputs.depth.id()},
                              binding{inputs.motion.id()},
                              binding{history.read().depth.borrow().id()},
                              binding{history.read().color.borrow().id()},
                              binding{history.read().confidence.borrow().id()},
                              binding{prepared[0].id()},
                              binding{prepared[1].id()},
                              binding{prepared[2].id()},
                              binding{prepared[3].id()},
                              clamp,
                              resolve,
                              binding{inputs.visibility.id()},
                              binding{history.read().visibility.borrow().id()},
                              uniforms_.visibility.binding()};
    draws_[1] = {&second,
                 history.write().resolve.borrow(),
                 {scratch.resource_set("temporal.accumulate", second.layout(0),
                                       std::span{bindings}.first(evaluation_.certified ? 12 : bindings.size()),
                                       history.write_index())}};
}

void temporal_resolve_pass::prepare_fused(pass_context& context, const scene_inputs& inputs) {
    auto& history = *context.history;
    auto& scratch = history.scratch();
    const auto history_colors = color_attachments(std::array{rgba16_float, rgba16_float});
    const auto& resolve = context.pipeline({resolve_set, evaluation_.variant()}, fullscreen_pipeline(history_colors));
    draws_[0] = {&resolve,
                 history.write().resolve.borrow(),
                 {scratch.resource_set(resolve_set, resolve.layout(0), evaluation_.bindings(), history.write_index())}};

    const auto depth_colors = color_attachments(std::array{r32_float});
    const auto& store = context.pipeline({depth_store_set, {}}, fullscreen_pipeline(depth_colors));
    draws_[1] = {&store,
                 history.write().depth_store.borrow(),
                 {scratch.resource_set(depth_store_set, store.layout(0),
                                       std::array{binding{inputs.depth.id()}, binding{inputs.motion.id()},
                                                  binding{clamp_.borrow().id()}, uniforms_.depth_store.binding()})}};
}

temporal_draw temporal_resolve_pass::replay(pass_context& context, const resolve_replay& again) const {
    const bool fine = resolves_fine(context);
    const auto program = fine ? again.fine : again.display;
    auto& scratch = context.history->scratch();
    temporal_draw draw;
    draw.pipeline =
        &context.pipeline({program, fine ? std::string_view{} : evaluation_.variant()},
                          again.shows_view ? post_pipeline(context.host_outputs) : fullscreen_pipeline(count_colors));
    draw.sets[0] =
        scratch.resource_set(program, draw.pipeline->layout(0), evaluation_.bindings(), context.history->write_index());
    uint32_t slot = 1;
    if (again.shows_view) {
        draw.sets.at(slot) = scratch.resource_set(debug_mode_set, draw.pipeline->layout(slot),
                                                  std::array{uniforms_.debug_mode.binding()});
        ++slot;
    }
    if (fine)
        draw.sets.at(slot) = temporal_fine_route::read_set(context, program, draw.pipeline->layout(slot));
    return draw;
}

void temporal_resolve_pass::record(pass_context& context) {
    const bool fine = resolves_fine(context);
    for (const auto& item : fine ? fine_.draws() : std::span<const temporal_draw>{draws_}) {
        item.record(context);
        ++context.result.scene_draw_count;
    }

    auto& history = *context.history;
    const auto& frame = context.frame;
    const auto& packed = frame.images.temporal_resolve;
    const auto uniforms = recorded_uniforms(packed, context.temporal->history_valid != 0, history.visibility());
    const khaoz_render_temporal_resolve_diagnostics recorded{
        .frame_index = context.temporal->frame_index,
        .entry = fine ? static_cast<uint32_t>(KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED) : frame.temporal_resolve.entry,
        .history_valid = context.temporal->history_valid,
        .history_readable = uniforms.readable ? 1U : 0U,
        .certified = evaluation_.certified ? 1U : 0U,
        .upscaled = packed.upscales() ? 1U : 0U,
        .sharpened = frame.images.filters.route.runs(post_filter::sharpen) ? 1U : 0U,
        .history_detail = context.temporal->history_detail,
        .detail_fallback = context.temporal->detail_fallback,
        .visibility_fully_lit = visibility_lit_ ? 1U : 0U,
        .visibility_ready = uniforms.visibility[2] > 0.0F ? 1U : 0U,
        .previous_jitter = {uniforms.visibility[0], uniforms.visibility[1]},
    };
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_RESOLVE, std::as_bytes(std::span{&recorded, 1}));

    // A Fine frame drew the visibility store together with its depth.
    if (!fine) {
        context.commands.copy_texture(visibility_, history.write().visibility.borrow());
        ++context.result.recorded_pass_count;
    }
    history.store_visibility(visibility_lit_, {frame.view.jitter_pixels[0], frame.view.jitter_pixels[1]});
}

} // namespace khaoz::render
