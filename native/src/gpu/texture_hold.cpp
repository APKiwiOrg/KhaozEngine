#include "texture_hold.hpp"
#include "handles.hpp"

namespace khaoz::gpu {

texture_hold::texture_hold(khaoz_gpu_handle texture) : texture_(texture), second_(registry().share_texture(texture)) {}

texture_hold::~texture_hold() {
    if (second_.id == 0 || !registry().names_texture(second_.id))
        return;
    if (registry().names_texture(texture_))
        registry().drop_shared(second_.id);
    else
        // Cached resource sets may name the second handle by now, and only this call tells them.
        khaoz_gpu_resource_destroy(second_.owner, second_.id, nullptr);
}

khaoz_gpu_handle texture_hold::handle() const noexcept {
    return second_.id == 0 || registry().names_texture(texture_) ? texture_ : second_.id;
}

} // namespace khaoz::gpu
