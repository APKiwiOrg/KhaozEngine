#include "platform_video_driver.hpp"

#include <SDL3/SDL.h>

#include <wayland-client-core.h>
#include <wayland-client-protocol.h>

#include <poll.h>

#include <array>
#include <bit>
#include <cerrno>
#include <chrono>
#include <memory>
#include <string_view>

namespace khaoz::platform {
namespace {

// libwayland's own headers cast a display to its proxy and a listener to a table of functions.
template <class To, class From> To recast(From* pointer) {
    // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast)
    return std::bit_cast<To>(pointer);
}

struct WaylandClient {
    std::unique_ptr<SDL_SharedObject, decltype(&SDL_UnloadObject)> library{SDL_LoadObject("libwayland-client.so.0"),
                                                                           SDL_UnloadObject};
    bool complete = library != nullptr;

    template <class T> T find(const char* name) {
        const SDL_FunctionPointer address = library == nullptr ? nullptr : SDL_LoadFunction(library.get(), name);
        complete = complete && address != nullptr;
        return recast<T>(address);
    }

// NOLINTNEXTLINE(bugprone-macro-parentheses): The argument is the name of a member.
#define KHAOZ_WAYLAND_FUNCTION(name) decltype(&::wl_##name) name = find<decltype(&::wl_##name)>("wl_" #name)
    KHAOZ_WAYLAND_FUNCTION(display_connect);
    KHAOZ_WAYLAND_FUNCTION(display_disconnect);
    KHAOZ_WAYLAND_FUNCTION(display_get_fd);
    KHAOZ_WAYLAND_FUNCTION(display_flush);
    KHAOZ_WAYLAND_FUNCTION(display_prepare_read);
    KHAOZ_WAYLAND_FUNCTION(display_cancel_read);
    KHAOZ_WAYLAND_FUNCTION(display_read_events);
    KHAOZ_WAYLAND_FUNCTION(display_dispatch_pending);
    KHAOZ_WAYLAND_FUNCTION(proxy_marshal_array_constructor);
    KHAOZ_WAYLAND_FUNCTION(proxy_add_listener);
    KHAOZ_WAYLAND_FUNCTION(proxy_destroy);
#undef KHAOZ_WAYLAND_FUNCTION
    const wl_interface* registry = find<const wl_interface*>("wl_registry_interface");
    const wl_interface* callback = find<const wl_interface*>("wl_callback_interface");
};

struct Answer {
    bool draws_frames{};
    bool complete{};
};

void announce(void* data, wl_registry*, uint32_t, const char* interface, uint32_t) {
    if (std::string_view(interface) == "zxdg_decoration_manager_v1")
        static_cast<Answer*>(data)->draws_frames = true;
}

void withdraw(void*, wl_registry*, uint32_t) {}

void finish(void* data, wl_callback*, uint32_t) { static_cast<Answer*>(data)->complete = true; }

constexpr wl_registry_listener registry_listener{announce, withdraw};
constexpr wl_callback_listener callback_listener{finish};

// libwayland's own roundtrip waits for a silent compositor without end.
bool wait_for(const WaylandClient& client, wl_display* display, const Answer& answer) {
    using namespace std::chrono;
    const auto deadline = steady_clock::now() + milliseconds(500);
    while (!answer.complete) {
        if (client.display_prepare_read(display) != 0) {
            if (client.display_dispatch_pending(display) < 0)
                return false;
            continue;
        }
        const auto left = duration_cast<milliseconds>(deadline - steady_clock::now()).count();
        pollfd socket{client.display_get_fd(display), POLLIN, 0};
        const int ready = left > 0 && client.display_flush(display) >= 0 ? poll(&socket, 1, static_cast<int>(left)) : 0;
        if (ready <= 0) {
            const bool interrupted = ready < 0 && errno == EINTR;
            client.display_cancel_read(display);
            if (!interrupted)
                return false;
        } else if (client.display_read_events(display) < 0 || client.display_dispatch_pending(display) < 0) {
            return false;
        }
    }
    return true;
}

FrameOffer ask_compositor() {
    // SDL takes no Wayland window here either. An inherited socket would be used up by the question.
    const char* session = SDL_getenv("XDG_SESSION_TYPE");
    if (SDL_getenv("WAYLAND_SOCKET") != nullptr ||
        (SDL_getenv("WAYLAND_DISPLAY") == nullptr && session != nullptr && SDL_strcasecmp(session, "wayland") != 0))
        return FrameOffer::unknown;

    const WaylandClient client;
    if (!client.complete)
        return FrameOffer::unknown;
    const std::unique_ptr<wl_display, decltype(client.display_disconnect)> display(client.display_connect(nullptr),
                                                                                   client.display_disconnect);
    if (display == nullptr)
        return FrameOffer::unknown;

    using Proxy = std::unique_ptr<wl_proxy, decltype(client.proxy_destroy)>;
    const auto request = [&](uint32_t opcode, const wl_interface* interface) {
        std::array<wl_argument, 1> id{};
        return Proxy(
            client.proxy_marshal_array_constructor(recast<wl_proxy*>(display.get()), opcode, id.data(), interface),
            client.proxy_destroy);
    };
    Answer answer;
    const auto listen = [&](const Proxy& proxy, const auto& listener) {
        return proxy != nullptr && client.proxy_add_listener(proxy.get(), recast<void (**)()>(&listener), &answer) == 0;
    };
    const auto registry = request(WL_DISPLAY_GET_REGISTRY, client.registry);
    const auto callback = request(WL_DISPLAY_SYNC, client.callback);
    if (!listen(registry, registry_listener) || !listen(callback, callback_listener) ||
        !wait_for(client, display.get(), answer))
        return FrameOffer::unknown;
    return answer.draws_frames ? FrameOffer::offered : FrameOffer::missing;
}

} // namespace

void prefer_a_framed_video_driver() {
    const char* chosen = SDL_GetHint(SDL_HINT_VIDEO_DRIVER);
    const auto offer = chosen == nullptr ? ask_compositor() : FrameOffer::unknown;
    if (const char* order = video_driver_order(chosen, offer))
        SDL_SetHintWithPriority(SDL_HINT_VIDEO_DRIVER, order, SDL_HINT_DEFAULT);
}

} // namespace khaoz::platform
