#include "point_shadow_faces.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

using enum gfx::vertex_format;
constexpr std::array colors{gfx::color_attachment{gfx::pixel_format::r32_float}};
constexpr std::array streams{gfx::vertex_stream{64}, gfx::vertex_stream{128, 1}};
constexpr std::array<gfx::vertex_attribute, 12> caster_attributes{{
    {0, 0, float3},
    {0, 12, float3},
    {0, 24, float4},
    {0, 40, float2},
    {0, 48, float4},
    {1, 0, float4},
    {1, 16, float4},
    {1, 32, float4},
    {1, 48, float4},
    {1, 64, float4},
    {1, 80, float4},
    {1, 96, float4},
}};

} // namespace

void point_shadow_pipelines::ensure(renderer_state& renderer, frame_pipeline_cache& cache) {
    if (caster_ != nullptr)
        return;
    if (layout_.borrow().id() == 0) {
        const auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
        layout_ = renderer.gpu.create_layout(
            std::array{gfx::layout_element{gfx::resource_kind::uniform_buffer, stages, true}});
    }
    const auto format = gfx::pixel_format::d32_float_s8_uint;
    const gfx::pipeline_desc caster{.streams = streams,
                                    .attributes = caster_attributes,
                                    .colors = colors,
                                    .depth = gfx::depth_attachment{format, true, true, gfx::compare::less_equal}};
    const gfx::pipeline_desc clear{.colors = colors,
                                   .depth = gfx::depth_attachment{format, true, true, gfx::compare::always}};
    clear_ = &cache.ensure(renderer.gpu, renderer.programs, renderer.resources, {"shadow.point-clear", {}}, clear,
                           layout_.borrow());
    caster_ = &cache.ensure(renderer.gpu, renderer.programs, renderer.resources, {"shadow.point", {}}, caster,
                            layout_.borrow());
}

point_shadow_face_ring::storage::storage(gfx::device gpu, gfx::layout_handle layout, uint32_t count)
    : faces(count), buffer(gpu.create_buffer(count * face_bytes, gfx::buffer_usage::uniform)),
      set(gpu.create_set(layout, std::array{gfx::resource_binding{buffer.borrow().id(), 0, face_bytes}})) {}

point_shadow_face_ring::point_shadow_face_ring(gfx::device gpu, gfx::layout_handle layout)
    : gpu_(gpu), layout_(layout), storage_(std::make_unique<storage>(gpu, layout, point_shadow_faces)),
      previous_(point_shadow_faces), image_(point_shadow_faces) {}

uint32_t point_shadow_face_ring::growth_for(std::size_t rows) const {
    constexpr std::size_t capacity_limit = std::numeric_limits<uint32_t>::max() / face_bytes;
    if (rows > capacity_limit / point_shadow_faces)
        throw std::length_error("The point shadow face image exceeds the GPU buffer limit");
    const auto count = rows * point_shadow_faces;
    if (count <= storage_->faces)
        return storage_->faces;
    return static_cast<uint32_t>(std::max(count, std::min(capacity_limit, std::size_t{storage_->faces} * 2)));
}

void point_shadow_face_ring::reserve_transient_rows(uint32_t rows) { reserve(std::size_t{rows} * 2); }

void point_shadow_face_ring::reserve(std::size_t rows) {
    const auto grown = growth_for(rows);
    if (grown == storage_->faces || (reserved_ && reserved_->faces == grown))
        return;
    auto replacement = std::make_unique<storage>(gpu_, layout_, grown);
    image_.reserve(grown);
    previous_.reserve(grown);
    reserved_ = std::move(replacement);
}

void point_shadow_face_ring::ensure(std::size_t rows) {
    if (growth_for(rows) == storage_->faces)
        return;
    reserve(rows);
    storage_ = std::move(reserved_);
}

std::span<point_face_image> point_shadow_face_ring::prepare() {
    image_ = previous_;
    image_.resize(storage_->faces);
    return image_;
}

void point_shadow_face_ring::abandon() noexcept {
    if (reserved_) {
        reserved_->set.abandon();
        reserved_->buffer.abandon();
    }
    storage_->set.abandon();
    storage_->buffer.abandon();
}

} // namespace khaoz::render
