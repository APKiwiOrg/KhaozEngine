#include "alsa_route_probe.hpp"

#include <miniaudio.h>

#if defined(MA_HAS_ALSA) && !defined(MA_NO_RUNTIME_LINKING)
#include <dlfcn.h>
#include <exception>
#include <memory>

// NOLINTBEGIN(bugprone-reserved-identifier) These are the opaque tags declared by ALSA's C headers.
struct _snd_config;
struct _snd_config_update;
struct _snd_output;
// NOLINTEND(bugprone-reserved-identifier)

namespace {

using AlsaConfig = _snd_config;
using AlsaUpdate = _snd_config_update;
using AlsaOutput = _snd_output;

template <class Procedure> Procedure resolve(ma_context& context, const char* symbol) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) POSIX specifies this conversion for dlsym.
    return reinterpret_cast<Procedure>(dlsym(context.alsa.asoundSO, symbol));
}

struct ConfigApi {
    int (*update)(AlsaConfig**, AlsaUpdate**, const char*);
    int (*free_update)(AlsaUpdate*);
    int (*delete_node)(AlsaConfig*);
    int (*search)(AlsaConfig*, const char*, const char*, AlsaConfig**);
    int (*open_buffer)(AlsaOutput**);
    int (*close_buffer)(AlsaOutput*);
    int (*save)(AlsaConfig*, AlsaOutput*);
    size_t (*buffer_string)(AlsaOutput*, char**);

    explicit ConfigApi(ma_context& context) noexcept
        : update(resolve<decltype(update)>(context, "snd_config_update_r")),
          free_update(resolve<decltype(free_update)>(context, "snd_config_update_free")),
          delete_node(resolve<decltype(delete_node)>(context, "snd_config_delete")),
          search(resolve<decltype(search)>(context, "snd_config_search_definition")),
          open_buffer(resolve<decltype(open_buffer)>(context, "snd_output_buffer_open")),
          close_buffer(resolve<decltype(close_buffer)>(context, "snd_output_close")),
          save(resolve<decltype(save)>(context, "snd_config_save")),
          buffer_string(resolve<decltype(buffer_string)>(context, "snd_output_buffer_string")) {}

    explicit operator bool() const noexcept {
        return update && free_update && delete_node && search && open_buffer && close_buffer && save && buffer_string;
    }
};

} // namespace

std::optional<std::string> khaoz::audio::read_alsa_route(ma_context& context) noexcept {
    const ConfigApi api(context);
    if (!api) {
        return std::nullopt;
    }

    // ALSA loads included files through hooks. A fresh private tree sees those changes while the active PCM stays open.
    AlsaConfig* root = nullptr;
    AlsaUpdate* update = nullptr;
    const auto loaded = api.update(&root, &update, nullptr);
    const std::unique_ptr<AlsaConfig, decltype(api.delete_node)> owned_root(root, api.delete_node);
    const std::unique_ptr<AlsaUpdate, decltype(api.free_update)> owned_update(update, api.free_update);
    if (loaded < 0 || root == nullptr) {
        return std::nullopt;
    }

    AlsaConfig* definition = nullptr;
    api.search(root, "pcm", "default", &definition);
    const std::unique_ptr<AlsaConfig, decltype(api.delete_node)> owned_definition(definition, api.delete_node);

    AlsaOutput* buffer = nullptr;
    const auto opened = api.open_buffer(&buffer);
    const std::unique_ptr<AlsaOutput, decltype(api.close_buffer)> owned_buffer(buffer, api.close_buffer);
    if (opened < 0 || api.save(root, buffer) < 0 || (definition != nullptr && api.save(definition, buffer) < 0)) {
        return std::nullopt;
    }

    char* data = nullptr;
    const size_t bytes = api.buffer_string(buffer, &data);
    if (data == nullptr) {
        return std::nullopt;
    }
    try {
        return std::string(data, bytes);
    } catch (const std::exception&) {
        return std::nullopt;
    }
}

#else

std::optional<std::string> khaoz::audio::read_alsa_route(ma_context&) noexcept { return std::nullopt; }

#endif
