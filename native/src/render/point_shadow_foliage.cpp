#include "point_shadow_foliage.hpp"

#include "foliage_vertex_layout.hpp"
#include "renderer_state.hpp"
#include "shadow_caster_math.hpp"

#include <algorithm>
#include <cstddef>
#include <tuple>

namespace khaoz::render {

void point_shadow_foliage::forget_released(const foliage_batch_store& batches) {
    std::erase_if(batches_, [&](const auto& entry) { return batches.batch(entry.first).token == 0; });
}

void point_shadow_foliage::collect(std::span<const casting_patch> patches, const asset_store& assets, bool fused,
                                   point_caster_index& index) {
    patches_ = patches;
    sources_.clear();
    prefixes_.clear();
    for (auto& [_, state] : batches_)
        state.source.reset();
    for (uint32_t number = 0; number < patches.size(); ++number) {
        const auto& patch = patches[number];
        auto& state = batches_[patch.batch.token];
        state.patches.resize(patch.batch.patches.size());
        state.spheres.resize(patch.batch.rest->plants().size());
        if (!state.patches[patch.row.patch].placed)
            place(state, patch.batch, assets);
        measure(state, patch, fused);
        if (!state.source) {
            state.source = static_cast<uint32_t>(sources_.size());
            sources_.push_back({&state, number});
        }
        prefixes_.push_back({*state.source, number, patch.row.instance_count});
    }
    add_plants(index);
}

// A plant whose mesh is gone takes no room, so the neighbours of the others are those managed has.
void point_shadow_foliage::place(batch_state& state, const foliage_batch_view& batch, const asset_store& assets) {
    state.placed = 0;
    state.origin.reset();
    for (std::size_t index = 0; index < state.patches.size(); ++index) {
        const auto& patch = batch.patches[index];
        auto& known = state.patches[index];
        if (!casts_shadow(patch) || (!known.placed && !assets.plant_mesh(patch.mesh_key)))
            continue;
        known.placed = true;
        known.slot = batch.anchor == nullptr ? state.placed : patch.first_instance;
        state.placed += patch.instance_count;
    }
}

void point_shadow_foliage::measure(batch_state& state, const casting_patch& patch, bool fused) {
    auto& known = state.patches[patch.row.patch];
    const auto& bounds = patch.mesh.shadow_bounds;
    if (known.bounds == bounds && known.fused == fused)
        return;
    known.bounds = bounds;
    known.fused = fused;
    const auto first = patch.batch.rest->first(patch.row.patch);
    const auto plants = patch.batch.rest->plants().subspan(first, patch.patch().instance_count);
    const auto* const anchor = patch.batch.anchor;
    std::ranges::transform(plants, state.spheres.begin() + first, [&](plant_transform transform) {
        for (std::size_t axis = 0; anchor != nullptr && axis < anchor->position.size(); ++axis)
            transform[12 + axis] = anchor_relative(anchor->position[axis], 0.0F, transform[12 + axis]);
        return world_sphere(bounds, transform, fused);
    });
}

void point_shadow_foliage::add_plants(point_caster_index& index) {
    const auto place_of = [&](const prefix& item) { return std::tuple{item.source, patches_[item.patch].row.patch}; };
    // The longest prefix of a patch comes first and holds the plants of the others.
    std::ranges::sort(prefixes_, [&](const prefix& left, const prefix& right) {
        const auto a = place_of(left);
        const auto b = place_of(right);
        return a != b ? a < b : left.count > right.count;
    });
    plants_.clear();
    first_number_ = index.size();
    const prefix* previous = nullptr;
    for (const auto& item : prefixes_) {
        const bool again = previous != nullptr && place_of(*previous) == place_of(item);
        previous = &item;
        if (again)
            continue;
        const auto& patch = patches_[item.patch];
        const auto& state = *sources_[item.source].state;
        const auto first = patch.batch.rest->first(patch.row.patch);
        const auto slot = state.patches[patch.row.patch].slot;
        for (uint32_t plant = 0; plant < item.count; ++plant) {
            plants_.push_back({item.source, item.patch, first + plant, slot + plant});
            index.add(state.spheres[first + plant]);
        }
    }
}

point_shadow_foliage::caster point_shadow_foliage::at(uint32_t number) const noexcept {
    const auto& plant = plants_[number - first_number_];
    const auto& patch = patches_[plant.patch];
    const auto* const anchor = patch.batch.anchor;
    return {patch.mesh.token, patch.batch.rest->plants()[plant.index], anchor == nullptr ? nullptr : &anchor->position};
}

point_shadow_foliage::row point_shadow_foliage::add_row(std::span<const uint32_t> numbers, uint32_t light) {
    const auto first = runs_.size();
    for (const auto number : numbers) {
        const auto& plant = plants_[number - first_number_];
        const auto& patch = patches_[plant.patch];
        const auto mesh_key = patch.patch().mesh_key;
        if (runs_.size() > first) {
            auto& last = runs_.back();
            if (last.source == plant.source && last.call.mesh_key == mesh_key &&
                last.call.first_instance + last.call.instance_count == plant.slot) {
                ++last.call.instance_count;
                continue;
            }
        }
        runs_.push_back({plant.source,
                         plant.patch,
                         {.batch_key = patch.row.batch_key,
                          .mesh_key = mesh_key,
                          .light = light,
                          .first_instance = plant.slot,
                          .instance_count = 1,
                          .reserved = 0}});
    }
    return {first, runs_.size() - first};
}

void point_shadow_foliage::prepare(pass_context& context, const point_shadow_pipelines& pipelines) {
    anchored_ = nullptr;
    for (const auto& item : sources_) {
        if (patches_[item.patch].batch.anchor == nullptr)
            item.state->buffer.reserve(context, item.state->placed);
        else if (anchored_ == nullptr)
            anchored_ =
                &context.pipeline({"foliage.prepared-point", {}},
                                  point_caster_pipeline(foliage_streams, foliage_attributes), pipelines.layout());
    }
}

void point_shadow_foliage::upload_plants(pass_context& context) {
    const auto origin = xyz(context.frame.view.render_origin);
    images_.clear();
    for (const auto& item : sources_) {
        auto& state = *item.state;
        const auto& batch = patches_[item.patch].batch;
        if (batch.anchor != nullptr || state.origin == origin)
            continue;
        // The host can submit a refused list, so what the buffer holds is unknown until this record publishes.
        state.origin.reset();
        state.written = origin;
        const auto start = images_.size();
        images_.resize(start + state.placed);
        for (uint32_t index = 0; index < state.patches.size(); ++index) {
            const auto& known = state.patches[index];
            if (!known.placed)
                continue;
            const auto plants =
                batch.rest->plants().subspan(batch.rest->first(index), batch.patches[index].instance_count);
            std::ranges::transform(plants, images_.begin() + static_cast<std::ptrdiff_t>(start + known.slot),
                                   [&](const plant_transform& transform) {
                                       rigid_image image{.model = transform, .tint = {1, 1, 1, 1}};
                                       for (std::size_t axis = 0; axis < origin.size(); ++axis)
                                           image.model[12 + axis] -= origin[axis];
                                       return image;
                                   });
        }
        const auto bytes = std::as_bytes(std::span{images_}.subspan(start));
        context.commands.update_buffer(state.buffer.buffer(), 0, bytes);
    }
    if (images_.empty())
        return;
    const auto bytes = std::as_bytes(std::span{images_});
    context.diagnostics.foliage_shadow.point_upload_bytes = bytes.size();
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES, bytes);
}

uint32_t point_shadow_foliage::draw(const pass_context& context, row runs, const point_shadow_pipelines& pipelines,
                                    gfx::graphics_set_binding face) const {
    if (runs.count == 0)
        return 0;
    const auto& commands = context.commands;
    std::optional<bool> bound;
    for (const auto& item : std::span{runs_}.subspan(runs.first, runs.count)) {
        const auto& [row, batch, mesh] = patches_[item.patch];
        const bool anchored = batch.anchor != nullptr;
        if (bound != anchored) {
            if (anchored)
                anchored_->bind(commands, std::array{face});
            else
                pipelines.bind_caster(commands, shadow_cast_kind::opaque, face);
            bound = anchored;
        }
        if (anchored)
            commands.set_resource_set(1, batch.anchor->set.borrow());
        commands.set_vertex_buffer(0, mesh.vertices);
        commands.set_vertex_buffer(1, anchored ? batch.instances : sources_[item.source].state->buffer.buffer());
        commands.set_index_buffer(mesh.indices, mesh.index_format);
        commands.draw_indexed(mesh.index_count, item.call.instance_count, 0, 0, item.call.first_instance);
    }
    return static_cast<uint32_t>(runs.count);
}

void point_shadow_foliage::keep_runs(pass_context& context) {
    if (runs_.empty())
        return;
    calls_.clear();
    for (const auto& item : runs_)
        calls_.push_back(item.call);
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS, std::as_bytes(std::span{calls_}));
}

void point_shadow_foliage::finish(bool recorded) noexcept {
    for (const auto& item : sources_) {
        auto& state = *item.state;
        if (recorded) {
            state.buffer.publish();
            if (state.written)
                state.origin = state.written;
        } else {
            state.buffer.discard();
        }
        state.written.reset();
    }
    sources_.clear();
    plants_.clear();
    patches_ = {};
}

void point_shadow_foliage::abandon() noexcept {
    for (auto& [_, state] : batches_)
        state.buffer.abandon();
}

} // namespace khaoz::render
