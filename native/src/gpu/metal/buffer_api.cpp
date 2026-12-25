#include "api.hpp"
#include "legacy.hpp"

#include <algorithm>
#include <ranges>

using namespace khaoz::gpu;
using namespace khaoz::metal;

namespace {

constexpr auto read_mode = abi_u32(KHAOZ_GPU_MAP_READ);
constexpr auto write_mode = abi_u32(KHAOZ_GPU_MAP_WRITE);

std::optional<uint32_t> map_mode(const buffer& value) {
    return value.map ? std::optional{value.map->mode} : std::nullopt;
}

void require_staging(const handle_record& value, khaoz_gpu_handle id) {
    if (!value.has(handle_flag::staging))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The buffer requires plain staging usage", id);
}

void refuse_busy(const buffer_use& use, const submission& work) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_DEVICE_STATE);
    details.subject = use.id;
    details.expected_kind = abi_u32(KHAOZ_GPU_KIND_BUFFER);
    details.binding = static_cast<uint32_t>(use.window.offset);
    details.invalid_value = static_cast<uint32_t>(use.window.length);
    details.limit = work.value;
    throw refusal_error{KHAOZ_ERROR_FAULTED, details, "The Metal buffer window is still in use by the GPU"};
}

struct readback_lease {
    buffer& target;

    ~readback_lease() { --target.readbacks; }
};

struct host_write_lease {
    observed_mutex& gate;
    buffer& target;

    ~host_write_lease() {
        const std::lock_guard lock(gate);
        target.host_write.reset();
    }
};

} // namespace

// The legacy ABI accepts opaque handles and fixed-width offsets in this order.
// NOLINTBEGIN(bugprone-easily-swappable-parameters)
khaoz_status khaoz::metal::legacy::buffer_create(khaoz_gpu_handle owner, const khaoz_gpu_buffer_desc* desc,
                                                 khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(id);
        const auto& request = descriptor(desc);
        if (request.size_bytes == 0 || (request.usage & ~uint32_t{255}) != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "Invalid Metal buffer size or usage");
        const auto structured = abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) | abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
        if ((request.usage & abi_u32(KHAOZ_GPU_BUFFER_UNIFORM)) != 0 && (request.usage & structured) != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                   "A ring-backed Metal uniform cannot also have a structured binding");
        auto value = std::make_shared<buffer>(device.adapter(), request, device.frame_count());
        const bool retained = value->staging || value->stride != 0;
        value->memory = {device.memory(),
                         {.buffers = value->logical_size, .capacity = retained ? value->storage->length() : 0}};
        result = registry().add_memory(owner, KHAOZ_GPU_KIND_BUFFER, value, value->logical_size, value->staging);
    });
}

khaoz_status khaoz::metal::legacy::buffer_update(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t offset,
                                                 const void* data, uint32_t length, khaoz_gpu_refusal* refusal) {
    return with_work(owner, refusal, [&](auto& device) {
        auto target = buffer_for(owner, id);
        require_data(data, length);
        require_range(target->logical_size, {offset, length}, id);
        if (length != 0)
            device.write_all(owner, {id, std::move(target), {offset, length}}, data);
    });
}

khaoz_status khaoz::metal::legacy::buffer_map(khaoz_gpu_handle owner, khaoz_gpu_handle id, uint32_t mode, void** data,
                                              khaoz_gpu_refusal* refusal) {
    clear_if_present(data);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(data);
        const auto target = buffer_for(owner, id);
        if (mode > abi_u32(KHAOZ_GPU_MAP_READ_WRITE))
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "Invalid Metal map mode", id);

        buffer_use use{id, target, {0, target->logical_size}};
        uint64_t reservation{};
        // Both waits of one read map count as one drain.
        std::optional<gpu::measured_wait> waiting;
        // Metal memory stays mapped after a loss, so a map gives its address and waits for nothing.
        if (target->stride != 0)
            end_on_loss(owner, nullptr,
                        [&] { device.settle_current_segment(*target, mode == read_mode ? &waiting : nullptr); });
        {
            const std::lock_guard lock(device.state());
            registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
            use.window.offset = uint64_t{target->stride} * device.current_segment();
            std::shared_ptr<submission> busy;
            if (mode != read_mode && !device.route().lost()) {
                device.completed_value();
                busy = device.conflicting_write(use);
            }
            const std::lock_guard admission(device.readback_gate());
            require_map_closed(map_mode(*target), {id, mode});
            if (target->readbacks.load() != 0)
                require_map_closed(read_mode, {id, mode});
            if (busy)
                refuse_busy(use, *busy);
            reservation = ++target->map_generation;
            target->map = mapping{mode, use.window};
            device.note_cpu_access();
            registry().set_map(id, mode);
        }

        try {
            device.test_checkpoints().buffer_map_reserved.pause();
            if (mode != write_mode)
                end_on_loss(owner, nullptr,
                            [&] { static_cast<void>(device.drain(wait_budget(infinite_wait), waiting)); });
            const std::lock_guard lock(device.state());
            registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
            if (!target->map || target->map_generation != reservation)
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_MAPPED, "The Metal map was revoked", id);
            result = target->contents + use.window.offset;
            report_loss(owner, refusal);
        } catch (...) {
            const std::lock_guard lock(device.state());
            if (target->map && target->map_generation == reservation) {
                {
                    const std::lock_guard admission(device.readback_gate());
                    target->map.reset();
                }
                registry().clear_map_if_live(id);
            }
            throw;
        }
    });
}

khaoz_status khaoz::metal::legacy::buffer_unmap(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                khaoz_gpu_refusal* refusal) {
    return with_device(owner, refusal, [&](auto& device) { device.unmap_buffer(owner, id); });
}

khaoz_status khaoz::metal::legacy::buffer_try_read(khaoz_gpu_handle owner, khaoz_gpu_handle id,
                                                   khaoz_gpu_handle fence_id, uint32_t offset, void* data,
                                                   uint32_t length, uint32_t* completed, khaoz_gpu_refusal* refusal) {
    clear_if_present(completed);
    return with_probe(owner, refusal, [&] {
        auto& result = output(completed);
        require_data(data, length);
        const auto device = try_device_for(owner, pin_wait::slot);
        if (device)
            device->route().require_live();

        registry().inspect(owner, fence_id, KHAOZ_GPU_KIND_FENCE);
        const auto metadata = registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
        require_staging(metadata, id);
        require_aligned({id, offset});
        require_range(metadata.payload(), {offset, length}, id);
        require_map_closed(metadata.map_mode(), {id, read_mode});
        if (!device)
            return;

        const device_activity::lease active(device->activity());
        if (!active)
            return;
        const auto target = registry().try_get<buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER, pin_wait::slot);
        const auto completion = registry().try_get<fence>(owner, fence_id, KHAOZ_GPU_KIND_FENCE, pin_wait::slot);
        if (target && completion)
            result = device->copy_completed_buffer({id, target, {offset, length}}, *completion, data) ? 1u : 0u;
    });
}
// NOLINTEND(bugprone-easily-swappable-parameters)

namespace khaoz::metal {

namespace {

bool uses_range(const submission& work, const buffer_use& use) noexcept {
    return std::ranges::any_of(
        work.uses, [&](const auto& other) { return use.target == other.target && overlaps(use.window, other.window); });
}

} // namespace

bool device::copy_completed_buffer(const buffer_use& use, const fence& completion, void* data) {
    {
        const std::lock_guard admission(readback_gate_);
        route().require_live();
        require_map_closed(map_mode(*use.target), {use.id, read_mode});
        const auto target = completion.target.load();
        const auto through = ready_value();
        const auto& writing = use.target->host_write;
        if (target == 0 || target > through || conflicting_work_after(use, through) ||
            (writing && overlaps(use.window, *writing)))
            return false;
        ++use.target->readbacks;
        note_cpu_access();
    }
    const readback_lease reading{*use.target};
    test_checkpoints_.buffer_read_reserved.pause();
    if (use.window.length != 0)
        std::memcpy(data, use.target->contents + use.window.offset, use.window.length);
    return true;
}

std::shared_ptr<submission> device::conflicting_work(const buffer_use& use) const noexcept {
    return conflicting_work_after(use, completed_);
}

std::shared_ptr<submission> device::conflicting_work_after(const buffer_use& use, uint64_t through) const noexcept {
    for (const auto& item : pending_ | std::views::reverse) {
        if (item->value <= through)
            break;
        if (uses_range(*item, use))
            return item;
    }
    return {};
}

std::shared_ptr<submission> device::protected_prefix(const buffer_use& use) const noexcept {
    if (!cocoa_owner_)
        return {};
    const auto overlaps_use = [&use](const auto& prefix) { return uses_range(*prefix, use); };
    for (const auto& item : pending_ | std::views::reverse) {
        if (item->value <= completed_)
            break;
        if (std::ranges::any_of(item->prefixes, overlaps_use))
            return item;
    }
    for (const auto& weak : segment_reservations_) {
        if (const auto pin = weak.lock()) {
            const auto prefixes = pin->prefixes | std::views::reverse;
            const auto match = std::ranges::find_if(prefixes, overlaps_use);
            if (match != prefixes.end())
                return *match;
        }
    }
    return {};
}

std::shared_ptr<submission> device::conflicting_write(const buffer_use& use) const noexcept {
    if (auto prefix = protected_prefix(use))
        return prefix;
    return conflicting_work(use);
}

void device::write(const buffer_use& use, const void* data) {
    const std::lock_guard lock(state_);
    route().require_live();
    completed_value();
    const auto busy = conflicting_write(use);
    {
        const std::lock_guard admission(readback_gate_);
        require_gpu_access(use);
        if (busy)
            refuse_busy(use, *busy);
        use.target->host_write = use.window;
    }
    const host_write_lease writing{readback_gate_, *use.target};
    test_checkpoints_.buffer_write_reserved.pause();
    std::memcpy(use.target->contents + use.window.offset, data, use.window.length);
}

void device::write_all(khaoz_gpu_handle owner, const buffer_use& use, const void* data) {
    if (use.target->stride == 0) {
        write(use, data);
        return;
    }

    std::list<uniform_patch> deferred;
    std::array<bool, max_segments> writes{};
    const auto plan_or_blocking_value = [&]() -> uint64_t {
        deferred.clear();
        registry().inspect(owner, use.id, KHAOZ_GPU_KIND_BUFFER);
        route().require_live();
        completed_value();
        for (uint32_t segment = 0; segment < frames_in_flight_; ++segment) {
            auto physical = use;
            physical.window.offset += uint64_t{use.target->stride} * segment;
            // A patch lands at the segment's next claim, too late for a recording that already holds it.
            const bool unsubmitted = (*unsubmitted_)[segment] != 0;
            const auto prefix = protected_prefix(physical);
            if (prefix && (unsubmitted || segment == current_segment_))
                refuse_busy(physical, *prefix);
            const auto work = conflicting_work(physical);
            if (work && (unsubmitted || frames_in_flight_ == 1))
                return work->value;

            const bool has_patch = std::ranges::any_of(patches_, [&](const auto& patch) {
                return patch.use.target == physical.target && overlaps(patch.use.window, physical.window);
            });
            writes[segment] = !has_patch && !prefix && !work;
            if (writes[segment]) {
                require_gpu_access(physical);
            } else {
                const auto* bytes = static_cast<const std::byte*>(data);
                deferred.push_back({std::move(physical), {bytes, bytes + use.window.length}});
            }
        }
        return 0;
    };
    std::unique_lock lock(state_);
    std::optional<gpu::measured_wait> stall;
    while (const auto value = plan_or_blocking_value()) {
        if (!stall)
            stall.emplace(counters_ != nullptr ? &counters_->stalls : nullptr);
        await_completion(lock, value);
    }
    stall.reset();
    for (uint32_t segment = 0; segment < frames_in_flight_; ++segment) {
        if (writes[segment]) {
            const auto offset = use.window.offset + uint64_t{use.target->stride} * segment;
            std::memcpy(use.target->contents + offset, data, use.window.length);
        }
    }
    if (counters_ != nullptr)
        counters_->defer(static_cast<uint32_t>(deferred.size()));
    patches_.splice(patches_.end(), deferred);
}

void device::apply_patches(uint32_t segment, std::list<uniform_patch>& applied) {
    completed_value();
    const auto queued = patches_.size();
    for (auto it = patches_.begin(); it != patches_.end();) {
        const auto& use = it->use;
        const bool blocked_by_older_patch = std::ranges::any_of(patches_.begin(), it, [&](const auto& earlier) {
            return earlier.use.target == use.target && overlaps(earlier.use.window, use.window);
        });
        if (use.window.offset / use.target->stride != segment || conflicting_write(use) || blocked_by_older_patch ||
            (use.target->map && overlaps(use.target->map->window, use.window))) {
            ++it;
            continue;
        }
        std::memcpy(use.target->contents + use.window.offset, it->bytes.data(), it->bytes.size());
        applied.splice(applied.end(), patches_, it++);
    }
    if (counters_ != nullptr)
        counters_->retire(static_cast<uint32_t>(queued - patches_.size()));
}

void device::settle_current_segment(const buffer& target, std::optional<gpu::measured_wait>* waiting) {
    std::list<uniform_patch> applied;
    std::unique_lock lock(state_);
    const auto blocking_value = [&]() -> uint64_t {
        completed_value();
        for (const auto& patch : patches_) {
            const auto& use = patch.use;
            if (use.target.get() != &target || use.window.offset / target.stride != current_segment_)
                continue;
            if (const auto work = conflicting_work(use))
                return work->value;
        }
        return 0;
    };
    if (waiting != nullptr) {
        while (const auto value = blocking_value()) {
            if (!*waiting)
                waiting->emplace(counters_ != nullptr ? &counters_->drains : nullptr);
            await_completion(lock, value);
        }
    }
    apply_patches(current_segment_, applied);
}

void device::unmap_buffer(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    const auto target = buffer_for(owner, id);
    std::list<uniform_patch> applied;
    const std::lock_guard lock(state_);
    gpu::registry().inspect(owner, id, KHAOZ_GPU_KIND_BUFFER);
    if (!target->map)
        return;

    const auto offset = target->map->window.offset;
    {
        const std::lock_guard admission(readback_gate_);
        target->map.reset();
        gpu::registry().set_map(id, std::nullopt);
    }
    if (target->stride != 0 && !route().lost())
        apply_patches(static_cast<uint32_t>(offset / target->stride), applied);
}

void device::release_child(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    if (window_ && window_->is_framebuffer(id))
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED,
                    "The Metal presentation framebuffer belongs to the device", id);
    std::shared_ptr<void> released;
    std::list<uniform_patch> dropped;
    {
        const std::lock_guard lock(state_);
        released = registry().remove(owner, id);
        for (auto it = patches_.begin(); it != patches_.end();) {
            if (it->use.id == id)
                dropped.splice(dropped.end(), patches_, it++);
            else
                ++it;
        }
        if (counters_ != nullptr)
            counters_->retire(static_cast<uint32_t>(dropped.size()));
    }
}

} // namespace khaoz::metal
