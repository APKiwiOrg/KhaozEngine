#include "point_shadow_faces.hpp"

#include "renderer_state.hpp"
#include "shadow_caster_streams.hpp"

#include <algorithm>
#include <array>
#include <initializer_list>
#include <limits>
#include <stdexcept>
#include <string_view>
#include <utility>

namespace khaoz::render {
namespace {

constexpr std::array colors{gfx::color_attachment{gfx::pixel_format::r32_float}};
constexpr auto depth_format = gfx::pixel_format::d32_float_s8_uint;

struct caster_program {
    shadow_cast_kind kind;
    std::string_view id;
    std::span<const gfx::vertex_attribute> attributes;
};

constexpr std::array<caster_program, caster_kinds> caster_programs{{
    {shadow_cast_kind::opaque, "shadow.point", solid_caster_attributes},
    {shadow_cast_kind::dissolving, "shadow.point-dissolve", dissolving_caster_attributes},
    {shadow_cast_kind::dissolving_inverted, "shadow.point-dissolve-inverted", dissolving_caster_attributes},
}};

} // namespace

gfx::pipeline_desc point_caster_pipeline(std::span<const gfx::vertex_stream> streams,
                                         std::span<const gfx::vertex_attribute> attributes) noexcept {
    return {.streams = streams,
            .attributes = attributes,
            .colors = colors,
            .depth = gfx::depth_attachment{depth_format, true, true, gfx::compare::less_equal}};
}

void point_shadow_pipelines::ensure(renderer_state& renderer, frame_pipeline_cache& cache) {
    if (interior_.borrow().id() != 0)
        return;
    if (layout_.borrow().id() == 0) {
        const auto stages = gfx::shader_stage::vertex | gfx::shader_stage::fragment;
        layout_ = renderer.gpu.create_layout(
            std::array{gfx::layout_element{gfx::resource_kind::uniform_buffer, stages, true}});
    }
    const auto create = [&](std::string_view id, const gfx::pipeline_desc& description) {
        return &cache.ensure(renderer.gpu, renderer.programs, renderer.resources, {id, {}}, description,
                             layout_.borrow());
    };
    clear_ = create("shadow.point-clear",
                    {.colors = colors, .depth = gfx::depth_attachment{depth_format, true, true, gfx::compare::always}});
    for (const auto& program : caster_programs)
        casters_.at(caster_index(program.kind)) =
            create(program.id, point_caster_pipeline(caster_streams, program.attributes));
    interior_ = renderer.gpu.create_set(casters_.at(caster_index(shadow_cast_kind::dissolving))->layout(1),
                                        std::array{gfx::resource_binding{renderer.rigid.placeholder(14).id()},
                                                   gfx::resource_binding{renderer.rigid.point_sampler().id()}});
}

void point_shadow_pipelines::bind_caster(const gfx::recorder& commands, shadow_cast_kind kind,
                                         gfx::graphics_set_binding face) const {
    casters_.at(caster_index(kind))->bind(commands, std::array{face});
    if (kind != shadow_cast_kind::opaque)
        commands.set_resource_set(1, interior_.borrow());
}

void point_shadow_pipelines::abandon() noexcept {
    interior_.abandon();
    layout_.abandon();
}

point_shadow_face_ring::storage::storage(gfx::device gpu, gfx::layout_handle layout, uint32_t count)
    : faces(count), buffer(gpu.create_buffer(count * face_bytes, gfx::buffer_usage::uniform)),
      set(gpu.create_set(layout, std::array{gfx::resource_binding{buffer.borrow().id(), 0, face_bytes}})) {}

point_shadow_face_ring::point_shadow_face_ring(gfx::device gpu, gfx::layout_handle layout, uint32_t base_rows)
    : gpu_(gpu), layout_(layout), storage_(std::make_unique<storage>(gpu, layout, point_shadow_faces)),
      previous_(point_shadow_faces), image_(point_shadow_faces) {
    // Begin precedes submission. Every base row can also need a transient row on the first write.
    layout_capacity_ = allocate(growth_for(std::size_t{base_rows} * 2));
}

uint32_t point_shadow_face_ring::growth_for(std::size_t rows) const {
    constexpr std::size_t capacity_limit = std::numeric_limits<uint32_t>::max() / face_bytes;
    if (rows > capacity_limit / point_shadow_faces)
        throw std::length_error("The point shadow face image exceeds the GPU buffer limit");
    const auto count = rows * point_shadow_faces;
    if (count <= storage_->faces)
        return storage_->faces;
    return static_cast<uint32_t>(std::max(count, std::min(capacity_limit, std::size_t{storage_->faces} * 2)));
}

std::unique_ptr<point_shadow_face_ring::storage> point_shadow_face_ring::allocate(uint32_t faces) {
    image_.reserve(faces);
    previous_.reserve(faces);
    return std::make_unique<storage>(gpu_, layout_, faces);
}

void point_shadow_face_ring::reserve_transient_rows(uint32_t rows) {
    const auto grown = growth_for(std::size_t{rows} * 2);
    if (grown != storage_->faces && (!reserved_ || reserved_->faces != grown))
        pending_ = allocate(grown);
}

void point_shadow_face_ring::commit_layout() noexcept {
    if (pending_)
        reserved_ = std::move(pending_);
    first_write_ = true;
}

void point_shadow_face_ring::ensure(std::size_t rows) {
    const auto grown = growth_for(rows);
    if (grown == storage_->faces)
        return;
    storage_ = reserved_ && reserved_->faces == grown ? std::move(reserved_) : allocate(grown);
    reserved_.reset();
}

bool point_shadow_face_ring::use_layout_capacity(uint32_t rows) noexcept {
    if (!first_write_ || !layout_capacity_ || rows > layout_capacity_->faces / point_shadow_faces)
        return false;
    storage_ = std::move(layout_capacity_);
    reserved_.reset();
    return true;
}

std::span<point_face_image> point_shadow_face_ring::prepare() {
    image_ = previous_;
    image_.resize(storage_->faces);
    return image_;
}

void point_shadow_face_ring::abandon() noexcept {
    for (auto* item : {pending_.get(), reserved_.get(), layout_capacity_.get(), storage_.get()}) {
        if (item == nullptr)
            continue;
        item->set.abandon();
        item->buffer.abandon();
    }
}

} // namespace khaoz::render
