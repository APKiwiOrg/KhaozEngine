#include "deformed_skin_pass.hpp"

#include "renderer_state.hpp"

namespace khaoz::render {

pass_access deformed_skin_upload::access(const pass_context& context) const {
    return {.active = !context.frame.images.skins.instances.empty()};
}

void deformed_skin_upload::prepare(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    vertices_.reserve(context.renderer.gpu, skins.vertices.size());
    instances_.reserve(context.renderer.gpu, skins.instances.size());
}

void deformed_skin_upload::record(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    upload(context.commands, vertices(), skins.vertices);
    upload(context.commands, instances(), skins.instances);
    context.result.skinned_stream_upload_bytes =
        std::as_bytes(std::span{skins.vertices}).size() + std::as_bytes(std::span{skins.instances}).size();
}

void deformed_skin_upload::publish() noexcept {
    vertices_.publish();
    instances_.publish();
}

void deformed_skin_upload::discard() noexcept {
    vertices_.discard();
    instances_.discard();
}

void deformed_skin_upload::abandon() noexcept {
    vertices_.abandon();
    instances_.abandon();
}

} // namespace khaoz::render
