#include "ground_pass.hpp"

#include "ambient_occlusion_pass.hpp"
#include "renderer_state.hpp"
#include "rigid_run_draws.hpp"
#include "rigid_vertex_layout.hpp"

#include <algorithm>
#include <span>
#include <string_view>

namespace khaoz::render {
namespace {

struct ground_program {
    std::string_view still;
    std::string_view motion;
};

constexpr std::array<ground_program, ground_pass::program_count> programs{{
    {"ground.tile", "ground.tile-motion"},
    {"ground.relief", "ground.relief-motion"},
    {"ground.relief-hex", "ground.relief-hex-motion"},
    {"ground.splat", "ground.splat-motion"},
}};

constexpr std::size_t place(uint32_t program) noexcept { return program - KHAOZ_ASSETS_PROGRAM_GROUND_TILE; }

// The motion programs of ground read the camera's motion alone, so they take no slot of a moving instance.
const frame_pipeline& ground_pipeline(pass_context& context, std::size_t program) {
    const auto layout = opaque_layout(context);
    const auto& output = layout.key().output;
    const frame_outputs outputs{layout, layout.opaque_colors(), true};
    gfx::pipeline_desc desc{.streams = rigid_streams, .attributes = rigid_attributes};
    outputs.apply(desc);
    enable_depth(desc, gfx::compare::less_equal, true);
    const auto& [still, motion] = programs.at(program);
    return context.pipeline({output.motion ? motion : still, output.model_variant()}, desc);
}

void each_ground_run(const pass_context& context, const auto& visit) {
    const auto& instances = context.frame.images.rigid;
    for (uint32_t index = 0; const auto& run : instances.runs) {
        const auto number = index++;
        if (!in_main_pass(instances, run))
            continue;
        const auto* mesh = context.meshes[number];
        if (mesh != nullptr && mesh->ground_material_key != 0)
            visit(number, mesh->ground_program);
    }
}

} // namespace

void reserve_ground_pipelines(pass_context& context) {
    each_ground_run(context,
                    [&](uint32_t, uint32_t program) { static_cast<void>(ground_pipeline(context, place(program))); });
}

pass_access ground_pass::access(const pass_context& context) const {
    // The opaque pass runs in every frame and already requires the maps the ground programs sample.
    const auto attachments = opaque_attachments(context);
    return {.reads = attachments, .writes = attachments};
}

void ground_pass::prepare(pass_context& context) {
    runs_.clear();
    tile_runs_.clear();
    pipelines_ = {};
    each_ground_run(context, [&](uint32_t run, uint32_t program) {
        (program == KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT ? runs_ : tile_runs_).push_back(run);
        if (auto& pipeline = pipelines_.at(place(program)); pipeline == nullptr)
            pipeline = &ground_pipeline(context, place(program));
    });
    runs_.insert(runs_.end(), tile_runs_.begin(), tile_runs_.end());
    if (!runs_.empty())
        framebuffer_ = opaque_framebuffer(context);
}

void ground_pass::bind_shared_rows(pass_context& context) {
    const auto used = std::ranges::find_if(pipelines_, [](const auto* pipeline) { return pipeline != nullptr; });
    if (used == pipelines_.end())
        return;
    const auto& pipeline = **used;
    const auto row = [&](uint32_t slot) { return context.renderer.rigid.bindings().shared(slot); };
    frame_set_ = context.targets.resource_set(
        "ground.frame", pipeline.layout(0),
        std::array{row(0), row(1), row(2), row(11), row(12), row(13), row(15), row(16), row(17)});
    motion_set_ = {};
    if (context.frame.images.has_motion)
        motion_set_ = context.targets.resource_set("ground.motion", pipeline.layout(2),
                                                   std::array{buffers_.motion()->frame.binding()});
}

void ground_pass::record(record_context& context) {
    if (runs_.empty())
        return;
    draws_.clear();
    const auto& commands = context.commands;
    commands.set_framebuffer(framebuffer_);
    commands.set_vertex_buffer(1, buffers_.instances.storage.borrow());
    commands.set_resource_set(0, frame_set_);
    if (motion_set_.id() != 0)
        commands.set_resource_set(2, motion_set_);

    const frame_pipeline* bound = nullptr;
    gfx::set_handle material;
    rigid_geometry_binding geometry;
    for (const auto number : runs_) {
        const auto& run = context.frame.images.rigid.runs[number];
        const auto& mesh = *context.meshes[number];
        const auto* pipeline = pipelines_.at(place(mesh.ground_program));
        if (pipeline != bound) {
            commands.set_pipeline(pipeline->pipeline());
            bound = pipeline;
        }
        const auto set = context.mesh_sets[number];
        if (set.id() != material.id()) {
            commands.set_resource_set(1, set);
            material = set;
        }
        geometry.bind(commands, mesh);
        const auto drawn = draw_main_pass(context, run, mesh);
        draws_.push_back({run.mesh_key, mesh.ground_material_key, mesh.ground_program, drawn});
    }
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS, std::as_bytes(std::span{draws_}));
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
