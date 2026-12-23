#include "device.hpp"

#include <algorithm>

namespace khaoz::metal {
using namespace gpu;
namespace {

struct compared_values {
    uint32_t actual{};
    uint32_t required{};
};

[[noreturn]] void refuse_draw(khaoz_gpu_reason reason, uint32_t slot, const char* message,
                              compared_values values = {}) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.binding = slot;
    details.invalid_value = values.actual;
    details.required_usage = values.required;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, message};
}

void require_outputs(const graphics_pipeline& pipeline, const framebuffer& target) {
    if (pipeline.samples != target.samples)
        refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, UINT32_MAX - 2, "The Metal sample counts differ",
                    {.actual = target.samples, .required = pipeline.samples});
    if (pipeline.colors.size() != target.color_count())
        refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, UINT32_MAX - 1, "The Metal color counts differ",
                    {.actual = static_cast<uint32_t>(target.color_count()),
                     .required = static_cast<uint32_t>(pipeline.colors.size())});
    for (uint32_t index = 0; index < target.color_count(); ++index) {
        if (pipeline.colors[index] != target.color_format(index))
            refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, index, "The Metal color formats differ",
                        {.actual = target.color_format(index), .required = pipeline.colors[index]});
    }
    const auto depth = target.depth_format();
    if (pipeline.depth_format.value_or(UINT32_MAX) != depth)
        refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, UINT32_MAX, "The Metal depth formats differ",
                    {.actual = depth, .required = pipeline.depth_format.value_or(UINT32_MAX)});
}

bool same_rect(const MTL::ScissorRect& left, const MTL::ScissorRect& right) noexcept {
    return left.x == right.x && left.y == right.y && left.width == right.width && left.height == right.height;
}

constexpr uint32_t every_vertex_slot = (uint32_t{1} << buffer_argument_limit) - 1;

} // namespace

void render_recording::bind_pipeline(std::shared_ptr<const graphics_pipeline> pipeline) {
    if (pipeline_ == pipeline)
        return;
    pipeline_ = std::move(pipeline);
    pipeline_dirty_ = true;
    dirty_vertices_ = every_vertex_slot;
    sets_.forget_emitted();
}

void render_recording::bind_set(uint32_t slot, set_binding set, uniform_segment segment) {
    if (slot >= set_limit)
        refuse_draw(KHAOZ_GPU_REASON_DRAW_SET_SLOT, slot, "The Metal set slot is outside its table", {.actual = slot});
    if (set.set)
        validate_dynamic_binding(set, slot, segment);
    sets_.bind(slot, std::move(set));
}

void render_recording::bind_vertex(uint32_t slot, geometry_binding buffer) {
    if (slot >= vertices_.size())
        refuse_draw(KHAOZ_GPU_REASON_VERTEX_SLOT, slot, "The Metal vertex slot is outside its table", {.actual = slot});
    auto& bound = vertices_[slot];
    if (bound && bound->data == buffer.data && bound->offset == buffer.offset)
        return;
    bound = std::move(buffer);
    dirty_vertices_ |= uint32_t{1} << slot;
}

void render_recording::bind_index(index_binding index) { index_ = std::move(index); }

void render_recording::apply_pipeline(MTL::RenderCommandEncoder& encoder) const {
    encoder.setRenderPipelineState(pipeline_->render.get());
    if (pipeline_->depth)
        encoder.setDepthStencilState(pipeline_->depth.get());
    encoder.setCullMode(pipeline_->cull);
    encoder.setTriangleFillMode(pipeline_->fill);
    encoder.setFrontFacingWinding(pipeline_->winding);
    encoder.setDepthClipMode(pipeline_->clip);
    const auto& blend = pipeline_->blend;
    encoder.setBlendColor(blend[0], blend[1], blend[2], blend[3]);
}

void render_recording::apply_arguments(MTL::RenderCommandEncoder& encoder, uint32_t segment) const {
    for (std::size_t stage = 0; stage < pipeline_->arguments.stages.size(); ++stage) {
        const auto& arguments = pipeline_->arguments.stages[stage];
        const bool vertex = stage == 0;
        emit_stage_arguments(arguments, sets_, segment,
                             argument_sink{
                                 [&](auto objects, auto offsets, auto range) {
                                     if (vertex)
                                         encoder.setVertexBuffers(objects, offsets, range);
                                     else
                                         encoder.setFragmentBuffers(objects, offsets, range);
                                 },
                                 [&](auto offset, auto index) {
                                     if (vertex)
                                         encoder.setVertexBufferOffset(offset, index);
                                     else
                                         encoder.setFragmentBufferOffset(offset, index);
                                 },
                                 [&](auto objects, auto range) {
                                     if (vertex)
                                         encoder.setVertexTextures(objects, range);
                                     else
                                         encoder.setFragmentTextures(objects, range);
                                 },
                                 [&](auto objects, auto range) {
                                     if (vertex)
                                         encoder.setVertexSamplerStates(objects, range);
                                     else
                                         encoder.setFragmentSamplerStates(objects, range);
                                 },
                             });
    }
}

std::vector<buffer_use> render_recording::prepare_buffers(uint32_t segment, instance_range instances, uint64_t vertices,
                                                          bool indexed) {
    const auto& target = pass.require_target();
    std::vector<buffer_use> uses;
    for (uint32_t slot = 0; slot < pipeline_->layouts.size(); ++slot) {
        const auto& expected = pipeline_->layouts[slot];
        if (expected->elements.empty())
            continue;
        const auto& binding = sets_[slot];
        if (!binding.set)
            refuse_draw(KHAOZ_GPU_REASON_DRAW_SET_MISSING, slot, "A required Metal set is unbound");
        if (!expected->matches(*binding.set->layout))
            refuse_draw(KHAOZ_GPU_REASON_DRAW_SET_INCOMPATIBLE, slot, "The bound Metal set has a different layout");
        for (uint32_t index = 0; index < binding.set->bindings.size(); ++index) {
            const auto& resource = binding.set->bindings[index];
            if (const auto* value = std::get_if<std::shared_ptr<buffer>>(&resource.object)) {
                const auto dynamic = expected->elements[index].dynamic_offset != 0 ? binding.offset : 0;
                const auto physical = uint64_t{(*value)->stride} * segment + resource.window.offset + dynamic;
                uses.push_back({resource.window.resource, *value, {physical, resource.window.range_bytes}});
            } else if (const auto* image = std::get_if<std::shared_ptr<texture>>(&resource.object)) {
                if (*image == target.depth || std::ranges::find(target.colors, *image) != target.colors.end()) {
                    khaoz_gpu_refusal details{};
                    details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_ATTACHMENT_SAMPLED);
                    details.binding = slot;
                    details.shader_stage = index;
                    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The Metal draw samples its attachment"};
                }
            }
        }
    }
    for (uint32_t slot = 0; slot < pipeline_->streams.size(); ++slot) {
        const auto& stream = pipeline_->streams[slot];
        if (stream.attribute_end == 0)
            continue;
        const auto& bound = vertices_[slot];
        if (!bound)
            refuse_draw(KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND, slot, "A required Metal vertex buffer is unbound");
        const auto remaining = bound->data->logical_size - bound->offset;
        uint64_t last_vertex = vertices;
        if (stream.instance_step != 0)
            last_vertex = (uint64_t{instances.first} + instances.count - 1) / stream.instance_step;
        uint64_t length = remaining;
        if (!indexed || stream.instance_step != 0) {
            if (remaining < stream.attribute_end || last_vertex > (remaining - stream.attribute_end) / stream.stride)
                refuse_draw(KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE, slot, "The Metal vertex fetch exceeds its buffer");
            length = last_vertex * stream.stride + stream.attribute_end;
        }
        uses.push_back({bound->handle, bound->data, {bound->offset, length}});
    }
    return uses;
}

MTL::RenderCommandEncoder* render_recording::prepare(device& device, recording& work, instance_range instances,
                                                     uint64_t vertices, bool indexed,
                                                     std::optional<buffer_use> indices) {
    const auto& target = pass.require_target();
    require_outputs(*pipeline_, target);
    auto buffers = prepare_buffers(work.segment, instances, vertices, indexed);
    const auto scissor = pass.scissor();
    if (scissor.width == 0 || scissor.height == 0)
        return nullptr;
    if (indices)
        buffers.push_back(std::move(*indices));
    {
        const std::lock_guard lock(device.state());
        for (const auto& use : buffers)
            require_gpu_access(use);
    }
    work.uses.reserve(work.uses.size() + buffers.size());
    device.prepare_drawable_write(work);
    work.compute.close();
    auto& encoder = pass.prepare(work.buffer());
    work.encoded = true;
    const auto fresh_encoder = emitted_epoch_ != pass.epoch();
    if (fresh_encoder) {
        dirty_vertices_ = every_vertex_slot;
        sets_.forget_emitted();
    }
    if (fresh_encoder || pipeline_dirty_)
        apply_pipeline(encoder);
    apply_arguments(encoder, work.segment);
    for (uint32_t slot = 0; slot < pipeline_->streams.size(); ++slot) {
        const auto& bound = vertices_[slot];
        if (bound && pipeline_->streams[slot].attribute_end != 0 && (dirty_vertices_ & (uint32_t{1} << slot)) != 0)
            encoder.setVertexBuffer(bound->data->storage.get(), bound->offset, buffer_argument_limit - 1 - slot);
    }
    if (fresh_encoder || !same_rect(emitted_scissor_, scissor))
        encoder.setScissorRect(scissor);
    emitted_epoch_ = pass.epoch();
    emitted_scissor_ = scissor;
    dirty_vertices_ = 0;
    pipeline_dirty_ = false;
    sets_.mark_emitted();
    std::ranges::move(buffers, std::back_inserter(work.uses));
    return &encoder;
}

void render_recording::draw(device& device, recording& work, const khaoz_gpu_draw_desc& request) {
    if (!pipeline_)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND,
               "No Metal pipeline is bound");
    if (request.vertex_count == 0 || request.instance_count == 0)
        return;
    auto* encoder = prepare(device, work, {request.instance_count, request.first_instance},
                            uint64_t{request.first_vertex} + request.vertex_count - 1, false, std::nullopt);
    if (encoder)
        encoder->drawPrimitives(pipeline_->topology, request.first_vertex, request.vertex_count, request.instance_count,
                                request.first_instance);
}

void render_recording::draw_indexed(device& device, recording& work, const khaoz_gpu_draw_indexed_desc& request) {
    if (!pipeline_)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND,
               "No Metal pipeline is bound");
    if (!index_)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND, "No Metal index buffer is bound");
    if (request.index_count == 0 || request.instance_count == 0)
        return;
    const auto& indices = *index_;
    const auto offset = uint64_t{indices.buffer.offset} + uint64_t{request.first_index} * indices.width;
    const auto bytes = uint64_t{request.index_count} * indices.width;
    if (offset + bytes > indices.buffer.data->logical_size)
        refuse_draw(KHAOZ_GPU_REASON_DRAW_INDEX_RANGE, request.first_index, "The Metal index window exceeds its buffer",
                    {.actual = request.index_count});
    const buffer_use index_use{indices.buffer.handle, indices.buffer.data, {offset, bytes}};
    auto* encoder = prepare(device, work, {request.instance_count, request.first_instance}, 0, true, index_use);
    if (encoder)
        encoder->drawIndexedPrimitives(pipeline_->topology, request.index_count,
                                       indices.width == 2 ? MTL::IndexTypeUInt16 : MTL::IndexTypeUInt32,
                                       indices.buffer.data->storage.get(), offset, request.instance_count,
                                       request.vertex_offset, request.first_instance);
}

} // namespace khaoz::metal
