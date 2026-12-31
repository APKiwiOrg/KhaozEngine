#include "canvas_uploads.hpp"

#include "render/gfx/gpu_call.hpp"
#include "render/gfx/recorder.hpp"

#include <algorithm>

namespace khaoz::render::canvas {
namespace {

gfx::resource_binding bind(const staged_buffer& buffer, size_t item_bytes) {
    return {buffer.buffer().id(), 0, gfx::detail::count(buffer.capacity() * item_bytes)};
}

} // namespace

void uploads::reserve(slot& storage, const upload_rows& rows) {
    try {
        const bool instances = storage.instances.reserve(gpu_, rows.instances.size());
        const bool fills = storage.fills.reserve(gpu_, std::max(rows.fills.size(), size_t{1}));
        const bool clips = storage.clips.reserve(gpu_, std::max(rows.clips.size(), size_t{1}));
        const bool quads = storage.quads.reserve(gpu_, rows.quads.size());
        if (!instances && !fills && !clips && !quads)
            return;
        const std::array bindings{bind(storage.instances, sizeof(instance)),
                                  gfx::resource_binding{view_.id(), 0, view_bytes_},
                                  bind(storage.fills, sizeof(khaoz_canvas_fill)), bind(storage.clips, sizeof(clip)),
                                  bind(storage.quads, sizeof(quad))};
        storage.set = gpu_.create_set(layout_, bindings);
        storage.instances.publish();
        storage.fills.publish();
        storage.clips.publish();
        storage.quads.publish();
    } catch (...) {
        storage.instances.discard();
        storage.fills.discard();
        storage.clips.discard();
        storage.quads.discard();
        throw;
    }
}

gfx::set_handle uploads::write(gfx::command_handle commands, const upload_rows& rows,
                               const gpu::recording_lifetime_info& lifetime) {
    const auto owner = gpu_.borrow();
    const auto free = std::ranges::find_if(slots_, [](const auto& storage) { return storage.recording.expired(); });
    auto& storage = free != slots_.end() ? *free : slots_.emplace_back();
    reserve(storage, rows);

    const bool direct = lifetime.direct_uploads;
    const gfx::recorder recorder{owner, commands};
    const auto update = [&](const staged_buffer& target, std::span<const std::byte> data) {
        if (data.empty())
            return;
        if (direct) {
            gpu_.upload_buffer(target.buffer(), 0, data);
        } else {
            recorder.update_buffer(target.buffer(), 0, data);
        }
    };
    update(storage.instances, std::as_bytes(rows.instances));
    update(storage.fills, std::as_bytes(rows.fills));
    update(storage.clips, std::as_bytes(rows.clips));
    update(storage.quads, std::as_bytes(rows.quads));
    if (direct)
        storage.recording = lifetime.token;
    return storage.set.borrow();
}

void uploads::abandon() noexcept {
    for (auto& storage : slots_) {
        storage.instances.abandon();
        storage.fills.abandon();
        storage.clips.abandon();
        storage.quads.abandon();
        storage.set.abandon();
    }
}

} // namespace khaoz::render::canvas
