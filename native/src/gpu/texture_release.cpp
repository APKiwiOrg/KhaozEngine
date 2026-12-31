#include "texture_release.hpp"
#include "handles.hpp"

#include <algorithm>
#include <atomic>
#include <map>
#include <mutex>
#include <vector>

namespace khaoz::gpu {
namespace {

struct listeners {
    std::mutex mutex;
    std::map<khaoz_gpu_handle, std::vector<std::weak_ptr<texture_release_listener>>> by_device;
    std::atomic_bool present{};
};

listeners& subscriptions() {
    static listeners active;
    return active;
}

} // namespace

void listen_for_texture_releases(khaoz_gpu_handle owner, const std::shared_ptr<texture_release_listener>& listener) {
    auto& active = subscriptions();
    const std::lock_guard lock(active.mutex);
    std::erase_if(active.by_device, [](const auto& entry) {
        return std::ranges::all_of(entry.second, [](const auto& observer) { return observer.expired(); });
    });
    active.by_device[owner].push_back(listener);
    active.present = true;
}

bool tracked_texture_release(texture_release_target target) {
    if (!subscriptions().present.load() || published_registry() == nullptr)
        return false;
    return std::get<0>(registry().get_live(
               handle_request<void>{target.owner, target.texture, KHAOZ_GPU_KIND_TEXTURE})) != nullptr;
}

void notify_texture_release(texture_release_target target) noexcept {
    auto& active = subscriptions();
    const std::lock_guard lock(active.mutex);
    const auto found = active.by_device.find(target.owner);
    if (found == active.by_device.end())
        return;
    std::erase_if(found->second, [target](const auto& observer) {
        if (const auto listener = observer.lock()) {
            listener->texture_released(target.texture);
            return false;
        }
        return true;
    });
    if (found->second.empty())
        active.by_device.erase(found);
    active.present = !active.by_device.empty();
}

} // namespace khaoz::gpu
