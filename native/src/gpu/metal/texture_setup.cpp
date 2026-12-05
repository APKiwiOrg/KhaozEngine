#include "device.hpp"

namespace khaoz::metal {

namespace {

constexpr uint64_t setup_limit = uint64_t{64} * 1024u * 1024u;

}

void device::queue_texture_upload(khaoz_gpu_handle id, std::shared_ptr<texture> target,
                                  const khaoz_gpu_texture_region& region, MTL::Buffer& upload, uint64_t pitch) {
    const submission_turn turn(*this);
    route().require_live();
    const auto bytes = pitch * region.height;
    if (setup_.work && setup_bytes_ + bytes > setup_limit)
        flush_setup_under_turn();
    if (!setup_.work) {
        setup_.work = open_recording(id);
        setup_.work->tracks_segment = false;
        setup_pending_.store(true);
    }
    auto& work = *setup_.work;
    work.upload_targets.push_back(std::move(target));
    auto encoder = work.open_blit();
    encoder->copyFromBuffer(&upload, 0, pitch, 0, MTL::Size{region.width, region.height, 1},
                            work.upload_targets.back()->image.get(), region.array_layer, region.mip_level,
                            MTL::Origin{region.x, region.y, 0});
    encoder->endEncoding();
    setup_bytes_ += bytes;
}

void device::flush_setup_under_turn() {
    if (!setup_.work)
        return;
    setup_bytes_ = 0;
    commit(setup_, {}, {});
    setup_pending_.store(false);
}

void device::flush_texture_setup() {
    const submission_turn turn(*this);
    flush_setup_under_turn();
}

} // namespace khaoz::metal
