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
        setup_.work = open_recording(id, false);
        setup_.work->tracks_segment = false;
    }
    auto& work = *setup_.work;
    work.uploads.push_back({std::move(target), NS::RetainPtr(&upload)});
    auto encoder = work.open_blit();
    encoder->copyFromBuffer(&upload, 0, pitch, 0, MTL::Size{region.width, region.height, 1},
                            work.uploads.back().target->image.get(), region.array_layer, region.mip_level,
                            MTL::Origin{region.x, region.y, 0});
    encoder->endEncoding();
    setup_bytes_ += bytes;
}

device::setup_commit device::reserve_setup(submissions& retired) {
    if (!setup_.work)
        return {};
    retire_completed(retired);
    auto item = next_submission();
    submissions admitted{item};
    auto work = std::move(setup_.work);
    item->uploads = std::move(work->uploads);
    {
        const std::lock_guard admission(readback_gate_);
        pending_.splice(pending_.end(), admitted);
    }
    setup_bytes_ = 0;
    return {std::move(item), std::move(work)};
}

void device::commit_setup(setup_commit setup) {
    if (!setup.work)
        return;
    if (!schedule(*setup.work, setup.item))
        setup.item->completion->signal();
    submitted_ = setup.item->value;
    setup.item->published = true;
    test_checkpoints_.after_publication.pause();
}

void device::flush_setup_under_turn() {
    if (!setup_.work)
        return;
    submissions retired;
    auto setup = [&] {
        const std::lock_guard lock(state_);
        return reserve_setup(retired);
    }();
    commit_setup(std::move(setup));
}

void device::flush_texture_setup() {
    const submission_turn turn(*this);
    flush_setup_under_turn();
}

} // namespace khaoz::metal
