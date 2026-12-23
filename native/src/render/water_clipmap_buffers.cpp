#include "water_clipmap_buffers.hpp"

#include <utility>

namespace khaoz::render {

void water_clipmap_buffers::prepare(gfx::device gpu, const water_images& water) {
    if (water.clipmaps.empty())
        return;
    staged_ = slices_;
    grows_ = staged_.fit(water.clipmap_extent);
    for (const auto& draw : water.draws) {
        if (draw.route != water_route::clipmap)
            continue;
        const auto& grid = water.clipmaps[draw.slice];
        if (!staged_.take(draw.plane, grid))
            continue;
        rebuilt_.push_back({draw.plane, grid.slice()});
        grid.append_to(vertices_, indices_);
    }
    if (grows_) {
        const auto& extent = staged_.extent();
        const uint32_t vertex_bytes = extent.planes * extent.vertices * uint32_t{sizeof(water_clipmap_vertex)};
        const uint32_t index_bytes = extent.planes * extent.indices * uint32_t{sizeof(uint32_t)};
        pending_.vertices = gpu.create_buffer(vertex_bytes, gfx::buffer_usage::vertex);
        pending_.indices = gpu.create_buffer(index_bytes, gfx::buffer_usage::index);
    }
    prepared_ = true;
}

void water_clipmap_buffers::record_uploads(pass_context& context) {
    const auto rebuilds = static_cast<uint32_t>(rebuilt_.size());
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS, std::as_bytes(std::span{&rebuilds, 1}));
    if (rebuilt_.empty())
        return;

    uploaded_ = true;
    const auto& extent = staged_.extent();
    std::span<const water_clipmap_vertex> vertices{vertices_};
    std::span<const uint32_t> indices{indices_};
    for (const auto& [plane, size] : rebuilt_) {
        context.commands.update_buffer(drawn().vertices.borrow(),
                                       plane * extent.vertices * uint32_t{sizeof(water_clipmap_vertex)},
                                       std::as_bytes(vertices.first(size.vertices)));
        context.commands.update_buffer(drawn().indices.borrow(), plane * extent.indices * uint32_t{sizeof(uint32_t)},
                                       std::as_bytes(indices.first(size.indices)));
        vertices = vertices.subspan(size.vertices);
        indices = indices.subspan(size.indices);
    }
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_VERTICES, std::as_bytes(std::span{vertices_}));
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_INDICES, std::as_bytes(std::span{indices_}));
}

void water_clipmap_buffers::bind(const gfx::recorder& commands) const {
    commands.set_index_buffer(drawn().indices.borrow(), gfx::index_format::uint32);
    commands.set_vertex_buffer(0, drawn().vertices.borrow());
}

void water_clipmap_buffers::draw(const gfx::recorder& commands, uint32_t plane, const water_clipmap_grid& grid) const {
    const auto& extent = staged_.extent();
    commands.draw_indexed(grid.slice().indices, 1, plane * extent.indices,
                          static_cast<int32_t>(plane * extent.vertices));
}

void water_clipmap_buffers::publish() noexcept {
    if (prepared_) {
        if (grows_)
            live_ = std::exchange(pending_, {});
        std::swap(slices_, staged_);
    }
    reset();
}

void water_clipmap_buffers::discard() noexcept {
    // The host can still submit the refused list, so a slice it wrote is not known to hold either grid.
    if (uploaded_ && !grows_)
        for (const auto& slice : rebuilt_)
            slices_.forget(slice.plane);
    pending_ = {};
    reset();
}

void water_clipmap_buffers::reset() noexcept {
    rebuilt_.clear();
    vertices_.clear();
    indices_.clear();
    prepared_ = grows_ = uploaded_ = false;
}

void water_clipmap_buffers::abandon() noexcept {
    for (auto* buffers : {&live_, &pending_}) {
        buffers->vertices.abandon();
        buffers->indices.abandon();
    }
}

} // namespace khaoz::render
