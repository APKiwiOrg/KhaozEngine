#pragma once

#include "platform_gestures.hpp"
#include "platform_icons.hpp"
#include "platform_window_lease.hpp"

#include <SDL3/SDL.h>

#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::platform {

khaoz_status refuse(khaoz_platform_result& result, khaoz_status_code status, khaoz_platform_reason reason,
                    const char* message);
khaoz_status sdl_failure(khaoz_platform_result& result);
uint32_t modifiers(SDL_Keymod value);

class PostedInput {
  public:
    bool install();
    uint32_t restore(SDL_Event& event) const;
    SDL_EventType gesture_type() const { return gesture_type_; }
    static bool set_relative_mode(SDL_Window* window, bool enabled);

  private:
    SDL_EventType motion_type_{SDL_EVENT_FIRST};
    SDL_EventType gesture_type_{SDL_EVENT_FIRST};

    static bool SDLCALL stamp(void* userdata, SDL_Event* event) noexcept;
};

struct EventBuffer {
    static constexpr size_t event_limit = 1024;
    static constexpr size_t text_limit = size_t{64} * 1024;

    std::vector<khaoz_platform_event> events;
    std::vector<char> text;

    EventBuffer();
    void clear();
};

struct RetainedBatch {
    EventBuffer input;
    std::vector<khaoz_platform_gamepad> gamepads;
    khaoz_platform_metrics metrics{};
    uint64_t id{};
};

class Window {
  public:
    SDL_Window* native;
    khaoz_platform_window* handle;
    bool focused{};
    bool fullscreen_unsettled{};
    bool minimize_pending{};

    Window(SDL_Window* native_window, khaoz_platform_window* token);

    GestureHook gestures;
    WindowIcons icons;
    WindowLease lease;
    void route_gesture(const khaoz_platform_event& event);
    khaoz_platform_metrics metrics();
    void route(const SDL_Event& event, uint32_t event_modifiers);
    void close_requested();
    void lose_input();
    bool set_capture(bool enabled);
    khaoz_status poll(const khaoz_platform_poll_request& request, khaoz_platform_poll_result& result,
                      const std::vector<khaoz_platform_gamepad>& gamepads, uint64_t new_id);

  private:
    struct Finger {
        SDL_TouchID touch;
        SDL_FingerID id;
        SDL_FPoint place;
    };

    EventBuffer pending_;
    RetainedBatch retained_;
    int logical_width_{};
    int logical_height_{};
    int pixel_width_{};
    int pixel_height_{};
    float pointer_x_{};
    float pointer_y_{};
    bool pointer_valid_{};
    std::optional<Finger> finger_;
    bool captured_{};
    bool overrun_{};
    bool close_requested_{};

    void enqueue(khaoz_platform_event event, std::string_view utf8 = {});
    khaoz_platform_event pointer_event(khaoz_platform_event_kind kind, uint32_t event_modifiers) const;
    void place_pointer(SDL_FPoint place);
    void press(uint32_t button, bool down, uint32_t event_modifiers);
    void touch(const SDL_TouchFingerEvent& event, uint32_t event_modifiers);
    void capture_changed(bool enabled, uint32_t event_modifiers);
    void seed_pointer();
};

struct CloseGamepad {
    void operator()(SDL_Gamepad* gamepad) const;
};

class Gamepads {
  public:
    void connect(SDL_JoystickID id);
    void disconnect(SDL_JoystickID id);
    void sample();
    void clear();
    const std::vector<khaoz_platform_gamepad>& snapshot() const;

  private:
    std::map<SDL_JoystickID, std::unique_ptr<SDL_Gamepad, CloseGamepad>> live_;
    std::vector<khaoz_platform_gamepad> snapshot_;
};

class Runtime {
  public:
    std::mutex mutex;

    bool on_owner() const;
    bool empty() const;
    Window* find(khaoz_platform_window* handle);
    SDL_EventType gesture_type() const { return posted_input_.gesture_type(); }
    khaoz_status create(const khaoz_platform_window_settings& settings, khaoz_platform_window*& handle,
                        khaoz_platform_result& result);
    void destroy(Window& window);
    void update_display_sleep() const;
    khaoz_status pump(khaoz_platform_result& result);
    khaoz_status set_capture(Window& window, bool enabled, khaoz_platform_result& result);
    khaoz_status poll(Window& window, const khaoz_platform_poll_request& request, khaoz_platform_poll_result& result);

  private:
    std::map<SDL_WindowID, Window> windows_;
    Gamepads gamepads_;
    PostedInput posted_input_;
    uint64_t owner_{};
    uintptr_t next_handle_{1};
    uint64_t next_batch_{1};
    bool drain_events();
    void route(SDL_Event& event);
    void lose_input();
};

Runtime& runtime();

// Covers a whole platform call, including SDL calls made after it released the runtime mutex.
class OwnerCall {
  public:
    OwnerCall() { active_ = true; }
    ~OwnerCall() { active_ = false; }
    OwnerCall(const OwnerCall&) = delete;
    OwnerCall& operator=(const OwnerCall&) = delete;

    static bool active() { return active_; }

  private:
    static inline thread_local bool active_{};
};

khaoz_status native_handles(SDL_Window* window, khaoz_platform_native_handles& handles);
#ifdef __APPLE__
void configure_cocoa_input_preferences();
void* cocoa_content_view(void* window);
#endif
bool fullscreen_unsettled_after_sync(bool unsettled, bool synced, std::string_view driver);
khaoz_status show_window(Window& window, bool activate, khaoz_platform_result& result);
khaoz_status minimize_window(Window& window, khaoz_platform_result& result);
khaoz_status restore_window(Window& window, khaoz_platform_result& result);
khaoz_status set_fullscreen(Window& window, bool enabled, khaoz_platform_result& result);
khaoz_status displays(uint32_t* ids, uint32_t capacity, uint32_t& required, khaoz_platform_result& result);
khaoz_status display(uint32_t id, char* name, uint32_t capacity, khaoz_platform_display& result);

} // namespace khaoz::platform
