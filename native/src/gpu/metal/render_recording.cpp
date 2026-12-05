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
    if (pipeline.colors.size() != target.colors.size())
        refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, UINT32_MAX - 1, "The Metal color counts differ",
                    {.actual = static_cast<uint32_t>(target.colors.size()),
                     .required = static_cast<uint32_t>(pipeline.colors.size())});
    for (uint32_t index = 0; index < target.colors.size(); ++index) {
        if (pipeline.colors[index] != target.colors[index]->desc.format)
            refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, index, "The Metal color formats differ",
                        {.actual = target.colors[index]->desc.format, .required = pipeline.colors[index]});
    }
    const auto depth = target.depth ? target.depth->desc.format : UINT32_MAX;
    if (pipeline.depth_format.value_or(UINT32_MAX) != depth)
        refuse_draw(KHAOZ_GPU_REASON_PIPELINE_FRAMEBUFFER, UINT32_MAX, "The Metal depth formats differ",
                    {.actual = depth, .required = pipeline.depth_format.value_or(UINT32_MAX)});
}

template <class Emit> void contiguous_runs(std::span<const argument_slot> slots, Emit emit) {
    while (!slots.empty()) {
        std::size_t length = 1;
        while (length < slots.size() && slots[length].index == slots.front().index + length)
            ++length;
        emit(slots.first(length), NS::Range{slots.front().index, length});
        slots = slots.subspan(length);
    }
}

} // namespace

void render_recording::bind_pipeline(std::shared_ptr<const graphics_pipeline> pipeline) {
    if (pipeline_ == pipeline)
        return;
    pipeline_ = std::move(pipeline);
    pipeline_dirty_ = arguments_dirty_ = vertices_dirty_ = true;
}

void render_recording::bind_set(uint32_t slot, set_binding set, uniform_segment segment) {
    if (slot >= sets_.size())
        refuse_draw(KHAOZ_GPU_REASON_DRAW_SET_SLOT, slot, "The Metal set slot is outside its table", {.actual = slot});
    if (set.set)
        validate_dynamic_binding(set, slot, segment);
    sets_[slot] = std::move(set);
    arguments_dirty_ = true;
}

void render_recording::bind_vertex(uint32_t slot, geometry_binding buffer) {
    if (slot >= vertices_.size())
        refuse_draw(KHAOZ_GPU_REASON_VERTEX_SLOT, slot, "The Metal vertex slot is outside its table", {.actual = slot});
    vertices_[slot] = std::move(buffer);
    vertices_dirty_ = true;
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
        contiguous_runs(arguments.buffers, [&](auto slots, auto range) {
            std::array<const MTL::Buffer*, buffer_argument_limit> objects{};
            std::array<NS::UInteger, buffer_argument_limit> offsets{};
            for (std::size_t i = 0; i < slots.size(); ++i) {
                const auto& slot = slots[i];
                const auto& bound = sets_[slot.set];
                const auto& entry = bound.set->bindings[slot.binding];
                const auto& value = *std::get<std::shared_ptr<buffer>>(entry.object);
                const auto dynamic = bound.set->layout->elements[slot.binding].dynamic_offset != 0 ? bound.offset : 0;
                objects[i] = value.storage.get();
                offsets[i] = uint64_t{value.stride} * segment + entry.window.offset + dynamic;
            }
            if (vertex)
                encoder.setVertexBuffers(objects.data(), offsets.data(), range);
            else
                encoder.setFragmentBuffers(objects.data(), offsets.data(), range);
        });
        contiguous_runs(arguments.textures, [&](auto slots, auto range) {
            std::array<const MTL::Texture*, 128> objects{};
            for (std::size_t i = 0; i < slots.size(); ++i) {
                const auto& slot = slots[i];
                objects[i] =
                    std::get<std::shared_ptr<texture>>(sets_[slot.set].set->bindings[slot.binding].object)->image.get();
            }
            if (vertex)
                encoder.setVertexTextures(objects.data(), range);
            else
                encoder.setFragmentTextures(objects.data(), range);
        });
        contiguous_runs(arguments.samplers, [&](auto slots, auto range) {
            std::array<const MTL::SamplerState*, 16> objects{};
            for (std::size_t i = 0; i < slots.size(); ++i) {
                const auto& slot = slots[i];
                objects[i] =
                    std::get<std::shared_ptr<sampler>>(sets_[slot.set].set->bindings[slot.binding].object)->state.get();
            }
            if (vertex)
                encoder.setVertexSamplerStates(objects.data(), range);
            else
                encoder.setFragmentSamplerStates(objects.data(), range);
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
    auto& encoder = pass.prepare(*work.commands.get());
    const auto changed = emitted_epoch_ != pass.epoch();
    if (changed || pipeline_dirty_)
        apply_pipeline(encoder);
    if (changed || arguments_dirty_)
        apply_arguments(encoder, work.segment);
    if (changed || vertices_dirty_) {
        for (uint32_t slot = 0; slot < pipeline_->streams.size(); ++slot) {
            const auto& bound = vertices_[slot];
            if (bound && pipeline_->streams[slot].attribute_end != 0)
                encoder.setVertexBuffer(bound->data->storage.get(), bound->offset, buffer_argument_limit - 1 - slot);
        }
    }
    encoder.setScissorRect(scissor);
    emitted_epoch_ = pass.epoch();
    pipeline_dirty_ = arguments_dirty_ = vertices_dirty_ = false;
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
