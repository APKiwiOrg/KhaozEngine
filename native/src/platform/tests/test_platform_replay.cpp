#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_platform.h"
#include "platform/platform_state.hpp"
#include "platform/platform_video_driver.hpp"
#include "platform_replay.hpp"
#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
#include "platform_lease.hpp"
#endif

#include <SDL3/SDL.h>
#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <initializer_list>
#include <limits>
#include <memory>
#include <ostream>
#include <span>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#endif

// The dummy driver supports relative mode but does not assign keyboard focus.
extern "C" void ke_test_inject_clipboard_read_fault();
extern "C" bool SDL_SetKeyboardFocus(SDL_Window* window);
extern "C" void SDL_SetMouseFocus(SDL_Window* window);
extern "C" bool SDL_GetRelativeMouseMode();
extern "C" void ke_test_accept_borders();
extern "C" bool SDL_SendWindowEvent(SDL_Window* window, SDL_EventType type, int first, int second);
#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
extern "C" void ke_test_set_pixel_density(SDL_Window* window, float density);
#endif
extern "C" void SDL_SendMouseMotion(Uint64 timestamp, SDL_Window* window, SDL_MouseID mouse_id, bool relative, float x,
                                    float y);
extern "C" void SDL_SendMouseButton(Uint64 timestamp, SDL_Window* window, SDL_MouseID mouse_id, Uint8 button,
                                    bool down);
extern "C" int SDL_AddTouch(SDL_TouchID touch, SDL_TouchDeviceType type, const char* name);
extern "C" void SDL_SendTouch(Uint64 timestamp, SDL_TouchID touch, SDL_FingerID finger, SDL_Window* window,
                              SDL_EventType type, float x, float y, float pressure);
extern "C" void SDL_SendTouchMotion(Uint64 timestamp, SDL_TouchID touch, SDL_FingerID finger, SDL_Window* window,
                                    float x, float y, float pressure);

namespace {
using khaoz::platform::test::Batch;
using khaoz::platform::test::pump;
using khaoz::platform::test::select_driver;
using khaoz::platform::test::Window;

static_assert(sizeof(khaoz_platform_event) == 60);
static_assert(sizeof(khaoz_platform_gamepad) == 32);
static_assert(sizeof(khaoz_platform_metrics) == 48);
static_assert(sizeof(khaoz_platform_poll_result) == 72);

constexpr SDL_TouchID touch_screen = 7;

void focus(SDL_WindowID window, bool focused) {
    SDL_Event event{};
    event.window.type = focused ? SDL_EVENT_WINDOW_FOCUS_GAINED : SDL_EVENT_WINDOW_FOCUS_LOST;
    event.window.windowID = window;
    REQUIRE(SDL_PushEvent(&event));
}

void key(SDL_WindowID window, SDL_Scancode code, SDL_EventType type, bool repeat = false,
         SDL_Keymod modifiers = SDL_KMOD_NONE) {
    SDL_Event event{};
    event.key.type = type;
    event.key.windowID = window;
    event.key.scancode = code;
    event.key.repeat = repeat;
    event.key.mod = modifiers;
    REQUIRE(SDL_PushEvent(&event));
}

void text_input(SDL_WindowID window, const char* utf8) {
    SDL_Event event{};
    event.text.type = SDL_EVENT_TEXT_INPUT;
    event.text.windowID = window;
    event.text.text = utf8;
    REQUIRE(SDL_PushEvent(&event));
}

struct PointerMotion {
    float x;
    float y;
    float dx;
    float dy;
};

void motion(SDL_WindowID window, PointerMotion sample) {
    SDL_Event event{};
    event.motion.type = SDL_EVENT_MOUSE_MOTION;
    event.motion.windowID = window;
    event.motion.x = sample.x;
    event.motion.y = sample.y;
    event.motion.xrel = sample.dx;
    event.motion.yrel = sample.dy;
    REQUIRE(SDL_PushEvent(&event));
}

void left_button_down(SDL_WindowID window, std::array<float, 2> position) {
    SDL_Event event{};
    event.button.type = SDL_EVENT_MOUSE_BUTTON_DOWN;
    event.button.windowID = window;
    event.button.button = SDL_BUTTON_LEFT;
    event.button.x = position[0];
    event.button.y = position[1];
    REQUIRE(SDL_PushEvent(&event));
}

void wheel(SDL_WindowID window, SDL_MouseWheelDirection direction = SDL_MOUSEWHEEL_NORMAL) {
    SDL_Event event{};
    event.wheel.type = SDL_EVENT_MOUSE_WHEEL;
    event.wheel.windowID = window;
    event.wheel.direction = direction;
    event.wheel.x = 0.25f;
    event.wheel.y = -0.75f;
    event.wheel.mouse_x = 14;
    event.wheel.mouse_y = 19;
    REQUIRE(SDL_PushEvent(&event));
}

struct VirtualPad {
    SDL_JoystickID id{};
    SDL_Joystick* joystick{};

    ~VirtualPad() { detach(); }

    void attach() {
        SDL_VirtualJoystickDesc descriptor{};
        SDL_INIT_INTERFACE(&descriptor);
        descriptor.type = SDL_JOYSTICK_TYPE_GAMEPAD;
        descriptor.naxes = SDL_GAMEPAD_AXIS_COUNT;
        descriptor.nbuttons = SDL_GAMEPAD_BUTTON_COUNT;
        id = SDL_AttachVirtualJoystick(&descriptor);
        REQUIRE(id != 0);
        joystick = SDL_OpenJoystick(id);
        REQUIRE(joystick != nullptr);
    }

    void detach() {
        if (joystick != nullptr) {
            SDL_CloseJoystick(joystick);
            joystick = nullptr;
        }
        if (id != 0) {
            SDL_DetachVirtualJoystick(id);
            id = 0;
        }
    }
};

struct PointerSample {
    uint32_t kind;
    float x, y, dx, dy;
    bool operator==(const PointerSample&) const = default;
};

struct TouchedWindow {
    Window window;
    SDL_Window* native{};
    Batch<> batch;

    void open(const char* title) {
        select_driver("dummy");
        window.create(title);
        native = SDL_GetWindowFromID(window.route(title));
        REQUIRE(SDL_AddTouch(touch_screen, SDL_TOUCH_DEVICE_DIRECT, "screen") >= 0);
        REQUIRE(SDL_SetKeyboardFocus(native));
        read();
    }

    void touch(SDL_EventType type, float x, float y, SDL_FingerID finger = 1, SDL_TouchID device = touch_screen) const {
        if (type == SDL_EVENT_FINGER_MOTION)
            SDL_SendTouchMotion(0, device, finger, native, x, y, 1.0f);
        else
            SDL_SendTouch(0, device, finger, native, type, x, y, 1.0f);
    }

    std::vector<PointerSample> read() {
        pump();
        REQUIRE(batch.poll(window) == KHAOZ_OK);
        std::vector<PointerSample> samples;
        for (const auto& event : std::span(batch.events).first(batch.result.event_count)) {
            if (event.kind == KHAOZ_PLATFORM_EVENT_MOUSE_MOVE || event.kind == KHAOZ_PLATFORM_EVENT_MOUSE_DOWN ||
                event.kind == KHAOZ_PLATFORM_EVENT_MOUSE_UP) {
                CHECK(event.code == 0);
                samples.push_back({event.kind, event.x, event.y, event.dx, event.dy});
            }
        }
        return samples;
    }
};

#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
using khaoz::platform::test::LeaseAttempt;
using khaoz::platform::test::PresentableWindow;
using khaoz::platform::test::request_lease;
using khaoz::platform::test::require_destroy_refused;

void window_event(SDL_WindowID window, SDL_EventType type) {
    SDL_Event event{};
    event.window.type = type;
    event.window.windowID = window;
    REQUIRE(SDL_PushEvent(&event));
}

struct PixelSize {
    uint32_t width;
    uint32_t height;
};

struct LeasedWindow {
    PresentableWindow window;
    LeaseAttempt attempt;
    khaoz::gpu::drawable_pixels last{};

    explicit LeasedWindow(const char* title) {
        window.create(title);
        attempt = request_lease(window.handle);
        REQUIRE(attempt.status == KHAOZ_OK);
        last = attempt.lease->drawable();
    }

    void show() const {
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_show(window.handle, 0, &result) == KHAOZ_OK);
    }
    void hide() const {
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_hide(window.handle, &result) == KHAOZ_OK);
    }
    void resize(int32_t width, int32_t height) const {
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_set_size(window.handle, width, height, &result) == KHAOZ_OK);
    }

    // Reads twice, because a read with no change since the last one keeps the sequence.
    void check_next(PixelSize size, bool available, uint64_t advance) {
        const auto next = attempt.lease->drawable();
        CHECK(next.width == size.width);
        CHECK(next.height == size.height);
        CHECK(next.available == available);
        CHECK(next.sequence == last.sequence + advance);
        CHECK(attempt.lease->drawable().sequence == next.sequence);
        last = next;
    }
};

void check_desktop_lease(const Window& window, const khaoz_platform_native_handles& handles, std::string_view driver) {
    constexpr std::array systems{
        std::pair{std::string_view("cocoa"), KHAOZ_GPU_WINDOW_COCOA},
        std::pair{std::string_view("windows"), KHAOZ_GPU_WINDOW_WIN32},
        std::pair{std::string_view("x11"), KHAOZ_GPU_WINDOW_XLIB},
        std::pair{std::string_view("wayland"), KHAOZ_GPU_WINDOW_WAYLAND},
    };
    const auto expected = std::ranges::find(systems, driver, [](const auto& entry) { return entry.first; });
    REQUIRE(expected != systems.end());
    const auto attempt = request_lease(window.handle);
    REQUIRE(attempt.status == KHAOZ_OK);
    const auto& host = attempt.lease->host();
    CHECK(host.kind == expected->second);
    CHECK(host.window == std::bit_cast<uintptr_t>(handles.window));
    CHECK_FALSE(attempt.lease->drawable().available);
    if (host.kind == KHAOZ_GPU_WINDOW_COCOA) {
        const auto target = attempt.lease->cocoa_target();
        CHECK(target.kind == khaoz::gpu::cocoa_target_kind::content_view);
        CHECK(target.target != nullptr);
    } else {
        // Win32 checks the window's thread and module before it returns these names.
        CHECK(attempt.lease->vulkan_extensions().size() == 2);
        CHECK(host.vulkan.create != nullptr);
    }
    require_destroy_refused(window.handle);
}
#endif
} // namespace

TEST_SUITE_BEGIN("platform");

TEST_CASE("WindowAbiOffscreenHandles") {
    select_driver();
    Window window;
    window.create("offscreen handles");

    khaoz_platform_native_handles handles{};
    CHECK(khaoz_platform_window_native_handles(window.handle, &handles) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(handles.result.reason == KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES);
    CHECK(handles.kind == KHAOZ_PLATFORM_WINDOW_KIND_NONE);
    CHECK(handles.window == nullptr);
    CHECK(handles.display == nullptr);
}

TEST_CASE("WindowAbiLifecycle") {
    REQUIRE(SDL_WasInit(0) == 0);
    CHECK(khaoz_native_abi_version() == KHAOZ_NATIVE_ABI_VERSION);
    khaoz_platform_display display{};
    REQUIRE(khaoz_platform_window_display(nullptr, 0, nullptr, 0, &display) == KHAOZ_OK);
    CHECK(display.bounds.width == 0);
    CHECK(display.bounds.height == 0);
    CHECK(SDL_WasInit(0) == 0);

    select_driver("khaoz-unavailable");
    Window window;
    khaoz_platform_result result{};
    const khaoz_platform_window_settings settings{sizeof(settings), KHAOZ_PLATFORM_RECORD_VERSION, "replay", 64, 48};
    CHECK(khaoz_platform_window_create(&settings, &window.handle, &result) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_NO_VIDEO_DRIVER);
    CHECK(window.handle == nullptr);
    CHECK(SDL_WasInit(0) == 0);

    select_driver();
    window.create("lifecycle");
    khaoz_platform_metrics metrics{};
    REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
    CHECK(metrics.bounds.width == 64);
    CHECK(metrics.bounds.height == 48);
    CHECK((metrics.flags & KHAOZ_PLATFORM_WINDOW_VISIBLE) == 0);
    CHECK((metrics.flags & KHAOZ_PLATFORM_WINDOW_TEXT_AVAILABLE) != 0);
    CHECK(metrics.display_id != 0);

    REQUIRE(khaoz_platform_window_display(window.handle, metrics.display_id, nullptr, 0, &display) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(display.bounds.width > 0);
    CHECK(display.usable_bounds.width > 0);
    CHECK(display.content_scale > 0);
    std::array<char, 256> name{};
    REQUIRE(khaoz_platform_window_display(window.handle, metrics.display_id, name.data(),
                                          static_cast<uint32_t>(name.size()), &display) == KHAOZ_OK);
    REQUIRE(display.name_bytes < name.size());
    CHECK(name.at(display.name_bytes) == '\0');
    REQUIRE(khaoz_platform_window_show(window.handle, 0, &result) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
    CHECK((metrics.flags & KHAOZ_PLATFORM_WINDOW_VISIBLE) != 0);
    REQUIRE(khaoz_platform_window_hide(window.handle, &result) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
    CHECK((metrics.flags & KHAOZ_PLATFORM_WINDOW_VISIBLE) == 0);
    REQUIRE(khaoz_platform_window_set_size(window.handle, 80, 50, &result) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
    CHECK(metrics.bounds.width == 80);
    CHECK(metrics.bounds.height == 50);

    khaoz_platform_result foreign_pump{};
    khaoz_platform_result foreign_destroy{};
    khaoz_status pump_status{};
    khaoz_status destroy_status{};
    std::thread foreign([&] {
        pump_status = khaoz_platform_pump(&foreign_pump);
        destroy_status = khaoz_platform_window_destroy(window.handle, &foreign_destroy);
    });
    foreign.join();
    CHECK(pump_status == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(foreign_pump.reason == KHAOZ_PLATFORM_REASON_WRONG_OWNER);
    CHECK(destroy_status == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(foreign_destroy.reason == KHAOZ_PLATFORM_REASON_WRONG_OWNER);

    REQUIRE(khaoz_platform_window_destroy(window.handle, &result) == KHAOZ_OK);
    CHECK(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_STALE_HANDLE);
    window.handle = nullptr;
    CHECK(SDL_WasInit(0) == 0);
}

TEST_CASE("WindowAbiMaximizedFlag") {
    select_driver();
    Window window;
    window.create("maximized");
    SDL_Window* native = SDL_GetWindowFromID(window.route("maximized"));
    const auto shows = [&](uint32_t flag) {
        khaoz_platform_metrics metrics{};
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_metrics(window.handle, &metrics, &result) == KHAOZ_OK);
        return (metrics.flags & flag) != 0;
    };
    CHECK_FALSE(shows(KHAOZ_PLATFORM_WINDOW_MAXIMIZED));

    REQUIRE(SDL_SendWindowEvent(native, SDL_EVENT_WINDOW_MAXIMIZED, 0, 0));
    CHECK(shows(KHAOZ_PLATFORM_WINDOW_MAXIMIZED));
    CHECK_FALSE(shows(KHAOZ_PLATFORM_WINDOW_MINIMIZED));
    REQUIRE(SDL_SendWindowEvent(native, SDL_EVENT_WINDOW_MINIMIZED, 0, 0));
    CHECK_FALSE(shows(KHAOZ_PLATFORM_WINDOW_MAXIMIZED));
    CHECK(shows(KHAOZ_PLATFORM_WINDOW_MINIMIZED));

    REQUIRE(SDL_SendWindowEvent(native, SDL_EVENT_WINDOW_MAXIMIZED, 0, 0));
    REQUIRE(SDL_SendWindowEvent(native, SDL_EVENT_WINDOW_RESTORED, 0, 0));
    CHECK_FALSE(shows(KHAOZ_PLATFORM_WINDOW_MAXIMIZED));
}

TEST_CASE("WindowAbiOrderedRetainedBatch") {
    select_driver();
    Window first;
    Window second;
    first.create("first");
    second.create("second");
    const auto first_id = first.route("first");
    const auto second_id = second.route("second");
    pump();

    focus(first_id, true);
    focus(second_id, true);
    key(first_id, SDL_SCANCODE_KP_ENTER, SDL_EVENT_KEY_DOWN, false, SDL_KMOD_LGUI);
    text_input(first_id, "\xc3\xa9\xf0\x9f\x8c\x8f");
    key(second_id, SDL_SCANCODE_B, SDL_EVENT_KEY_DOWN);
    pump();
    key(second_id, SDL_SCANCODE_C, SDL_EVENT_KEY_DOWN);

    khaoz_platform_event sentinel{};
    sentinel.kind = KHAOZ_PLATFORM_EVENT_CLOSE;
    const khaoz_platform_poll_request too_small{
        sizeof(too_small), KHAOZ_PLATFORM_RECORD_VERSION, 0, &sentinel, nullptr, nullptr, 1, 0, 0};
    khaoz_platform_poll_result required{};
    REQUIRE(khaoz_platform_window_poll(first.handle, &too_small, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(sentinel.kind == KHAOZ_PLATFORM_EVENT_CLOSE);
    CHECK(required.result.reason == KHAOZ_PLATFORM_REASON_CAPACITY);
    CHECK(required.event_count == 3);
    CHECK(required.text_bytes == 6);
    REQUIRE(required.batch_id != 0);

    Batch other;
    REQUIRE(other.poll(second) == KHAOZ_OK);
    REQUIRE(other.result.event_count == 2);
    CHECK(other.events[1].code == KHAOZ_PLATFORM_KEY_B);
    REQUIRE(other.poll(second, required.batch_id) == KHAOZ_ERROR_STALE_HANDLE);

    khaoz_platform_result resize{};
    REQUIRE(khaoz_platform_window_set_size(first.handle, 80, 50, &resize) == KHAOZ_OK);
    key(first_id, SDL_SCANCODE_KP_ENTER, SDL_EVENT_KEY_UP);
    pump();
    Batch retry;
    REQUIRE(retry.poll(first, required.batch_id) == KHAOZ_OK);
    REQUIRE(retry.result.event_count == 3);
    CHECK(retry.result.batch_id == required.batch_id);
    CHECK(retry.result.metrics.bounds.width == required.metrics.bounds.width);
    CHECK(retry.events[0].kind == KHAOZ_PLATFORM_EVENT_FOCUS);
    CHECK(retry.events[1].kind == KHAOZ_PLATFORM_EVENT_KEY_DOWN);
    CHECK(retry.events[1].code == KHAOZ_PLATFORM_KEY_ENTER);
    CHECK(retry.events[1].modifiers == KHAOZ_PLATFORM_MOD_SUPER);
    CHECK(retry.events[2].kind == KHAOZ_PLATFORM_EVENT_TEXT);
    CHECK(retry.events[2].text_offset == 0);
    CHECK(retry.events[2].text_bytes == 6);
    CHECK(std::string_view(retry.text.data(), retry.result.text_bytes) == "\xc3\xa9\xf0\x9f\x8c\x8f");

    REQUIRE(retry.poll(first) == KHAOZ_OK);
    REQUIRE(retry.result.event_count == 1);
    CHECK(retry.result.metrics.bounds.width == 80);
    CHECK(retry.events[0].kind == KHAOZ_PLATFORM_EVENT_KEY_UP);
    REQUIRE(other.poll(second) == KHAOZ_OK);
    REQUIRE(other.result.event_count == 1);
    CHECK(other.events[0].code == KHAOZ_PLATFORM_KEY_C);
}

TEST_CASE("WindowAbiFocusRepeatCapture") {
    select_driver("dummy");
    Window window;
    window.create("focus");
    const auto id = window.route("focus");
    auto* native = SDL_GetWindowFromID(id);
    REQUIRE(SDL_SetKeyboardFocus(native));
    pump();

    key(id, SDL_SCANCODE_A, SDL_EVENT_KEY_DOWN, false, SDL_KMOD_LCTRL);
    key(id, SDL_SCANCODE_A, SDL_EVENT_KEY_DOWN, true, SDL_KMOD_LCTRL);
    text_input(id, "a");
    SDL_SetModState(SDL_KMOD_LCTRL);
    wheel(id);
    SDL_SetModState(SDL_KMOD_NONE);
    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2021
    wheel(id, SDL_MOUSEWHEEL_FLIPPED);
    motion(id, {32, 33, 2, 3});
    left_button_down(id, {40, 45});
    khaoz_platform_result result{};
    REQUIRE(khaoz_platform_window_set_capture(window.handle, 1, &result) == KHAOZ_OK);
    REQUIRE(SDL_GetRelativeMouseMode());

    motion(id, {99, 88, 4, -5});
    REQUIRE(SDL_SetKeyboardFocus(nullptr));
    REQUIRE_FALSE(SDL_GetRelativeMouseMode());
    key(id, SDL_SCANCODE_A, SDL_EVENT_KEY_DOWN, true);
    text_input(id, "ignored");
    pump();
    REQUIRE(SDL_SetKeyboardFocus(native));
    text_input(id, "\xc3\xa9");
    pump();

    Batch batch;
    REQUIRE(batch.poll(window) == KHAOZ_OK);
    REQUIRE(batch.result.event_count == 15);
    CHECK(batch.events[1].kind == KHAOZ_PLATFORM_EVENT_KEY_DOWN);
    CHECK(batch.events[2].kind == KHAOZ_PLATFORM_EVENT_KEY_REPEAT);
    CHECK(batch.events[3].kind == KHAOZ_PLATFORM_EVENT_TEXT);
    CHECK(batch.events[4].kind == KHAOZ_PLATFORM_EVENT_WHEEL);
    CHECK(batch.events[4].modifiers == KHAOZ_PLATFORM_MOD_CONTROL);
    CHECK(batch.events[4].dx == -0.25f);
    CHECK(batch.events[4].dy == -0.75f);
    CHECK(batch.events[4].x == 14);
    CHECK(batch.events[4].y == 19);
    CHECK(batch.events[5].kind == KHAOZ_PLATFORM_EVENT_WHEEL);
    CHECK(batch.events[5].modifiers == 0);
    CHECK(batch.events[5].dx == -0.25f);
    CHECK(batch.events[5].dy == -0.75f);
    CHECK(batch.events[6].kind == KHAOZ_PLATFORM_EVENT_MOUSE_MOVE);
    CHECK(batch.events[6].x == 32);
    CHECK(batch.events[6].y == 33);
    CHECK(batch.events[7].kind == KHAOZ_PLATFORM_EVENT_MOUSE_DOWN);
    CHECK(batch.events[7].x == 40);
    CHECK(batch.events[7].y == 45);
    CHECK(batch.events[8].kind == KHAOZ_PLATFORM_EVENT_CAPTURE);
    CHECK(batch.events[8].code == 1);
    CHECK(batch.events[8].dx == 0);
    CHECK(batch.events[8].dy == 0);
    CHECK(batch.events[9].kind == KHAOZ_PLATFORM_EVENT_MOUSE_MOVE);
    CHECK(batch.events[9].x == 40);
    CHECK(batch.events[9].y == 45);
    CHECK(batch.events[9].dx == 4);
    CHECK(batch.events[9].dy == -5);
    CHECK(batch.events[10].kind == KHAOZ_PLATFORM_EVENT_FOCUS);
    CHECK(batch.events[10].code == 0);
    CHECK(batch.events[11].kind == KHAOZ_PLATFORM_EVENT_CAPTURE);
    CHECK(batch.events[11].code == 0);
    CHECK(batch.events[12].kind == KHAOZ_PLATFORM_EVENT_KEY_REPEAT);
    CHECK(batch.events[13].kind == KHAOZ_PLATFORM_EVENT_FOCUS);
    CHECK(batch.events[13].code == 1);
    CHECK(batch.events[14].kind == KHAOZ_PLATFORM_EVENT_TEXT);
    CHECK(batch.events[14].text_offset == 1);
    CHECK(std::string_view(batch.text.data(), batch.result.text_bytes) == "a\xc3\xa9");
    CHECK((batch.result.metrics.flags & KHAOZ_PLATFORM_WINDOW_CAPTURED) == 0);
    CHECK_FALSE(SDL_GetRelativeMouseMode());

    SDL_SendMouseMotion(0, native, 0, false, 10, 20);
    REQUIRE(khaoz_platform_window_set_capture(window.handle, 1, &result) == KHAOZ_OK);
    REQUIRE(SDL_GetRelativeMouseMode());
    pump();
    REQUIRE(batch.poll(window) == KHAOZ_OK);

    Batch<khaoz::platform::EventBuffer::event_limit> full;
    const size_t wheel_count = full.events.size() - 2;
    for (size_t i = 0; i < wheel_count; ++i)
        wheel(id);
    SDL_SendMouseMotion(0, native, 0, true, 15, 5);
    REQUIRE(khaoz_platform_window_set_capture(window.handle, 0, &result) == KHAOZ_OK);
    REQUIRE_FALSE(SDL_GetRelativeMouseMode());
    pump();

    REQUIRE(full.poll(window) == KHAOZ_OK);
    REQUIRE(full.result.event_count == full.events.size());
    CHECK(full.events[wheel_count - 1].kind == KHAOZ_PLATFORM_EVENT_WHEEL);
    const auto& physical_motion = full.events[wheel_count];
    CHECK(physical_motion.kind == KHAOZ_PLATFORM_EVENT_MOUSE_MOVE);
    CHECK(physical_motion.x == 10);
    CHECK(physical_motion.y == 20);
    CHECK(physical_motion.dx == 15);
    CHECK(physical_motion.dy == 5);
    CHECK(full.events.back().kind == KHAOZ_PLATFORM_EVENT_CAPTURE);
    CHECK(full.events.back().code == 0);
}

TEST_CASE("WindowAbiTouchIsTheLeftButton") {
    TouchedWindow target;
    target.open("touch");
    const auto tap = [](float x) {
        return std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, x, 24, 0, 0},
                                          {KHAOZ_PLATFORM_EVENT_MOUSE_DOWN, x, 24, 0, 0},
                                          {KHAOZ_PLATFORM_EVENT_MOUSE_UP, x, 24, 0, 0}};
    };
    const auto tapped = [](TouchedWindow& touched, float x, SDL_FingerID finger = 1) {
        touched.touch(SDL_EVENT_FINGER_DOWN, x / 64, 0.5f, finger);
        touched.touch(SDL_EVENT_FINGER_UP, x / 64, 0.5f, finger);
        return touched.read();
    };

    SUBCASE("only the first finger counts") {
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        target.touch(SDL_EVENT_FINGER_DOWN, 0.75f, 0.75f, 2);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.5f, 0.25f, 2);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.5f, 0.5f);
        target.touch(SDL_EVENT_FINGER_UP, 0.5f, 0.25f, 2);
        target.touch(SDL_EVENT_FINGER_MOTION, 2.0f, -1.0f);
        target.touch(SDL_EVENT_FINGER_UP, 2.0f, -1.0f);
        CHECK(target.read() == std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 16, 24, 0, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_DOWN, 16, 24, 0, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 32, 24, 16, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 63, 0, 31, -24},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_UP, 63, 0, 0, 0}});
    }
    SUBCASE("a held key counts from the moment of the touch") {
        SDL_SetModState(SDL_KMOD_LSHIFT);
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        SDL_SetModState(SDL_KMOD_NONE);
        target.touch(SDL_EVENT_FINGER_UP, 0.25f, 0.5f);
        REQUIRE(target.read() == tap(16));
        CHECK(target.batch.events[1].modifiers == KHAOZ_PLATFORM_MOD_SHIFT);
        CHECK(target.batch.events[2].modifiers == 0);
    }
    SUBCASE("a trackpad and a pen already are the pointer") {
        for (const SDL_TouchID device : {SDL_MOUSE_TOUCHID, SDL_PEN_TOUCHID}) {
            REQUIRE(SDL_AddTouch(device, SDL_TOUCH_DEVICE_INDIRECT_ABSOLUTE, "pointer") >= 0);
            target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f, 1, device);
            target.touch(SDL_EVENT_FINGER_MOTION, 0.75f, 0.5f, 1, device);
            target.touch(SDL_EVENT_FINGER_UP, 0.75f, 0.5f, 1, device);
            CHECK(target.read().empty());
        }
    }
    SUBCASE("a captured pointer has no place") {
        CHECK(tapped(target, 16) == tap(16));
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_set_capture(target.window.handle, 1, &result) == KHAOZ_OK);
        for (const float place : {0.25f, 0.75f}) {
            target.touch(SDL_EVENT_FINGER_DOWN, place, place);
            target.touch(SDL_EVENT_FINGER_MOTION, 0.5f, place);
            target.touch(SDL_EVENT_FINGER_UP, 0.5f, place);
        }
        // The way from one touch to the next must not turn the camera.
        CHECK(target.read() == std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_DOWN, 16, 24, 0, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_UP, 16, 24, 0, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_DOWN, 16, 24, 0, 0},
                                                          {KHAOZ_PLATFORM_EVENT_MOUSE_UP, 16, 24, 0, 0}});
    }
    SUBCASE("capture ends during the touch") {
        const auto capture = [&](uint32_t enabled) {
            khaoz_platform_result result{};
            REQUIRE(khaoz_platform_window_set_capture(target.window.handle, enabled, &result) == KHAOZ_OK);
        };
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        capture(1);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.5f, 0.5f);
        capture(0);
        REQUIRE(target.read().size() == 2);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.625f, 0.5f);
        CHECK(target.read() == std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 40, 24, 8, 0}});
    }
    SUBCASE("the mouse leaves during the touch") {
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        SDL_SetMouseFocus(nullptr);
        target.touch(SDL_EVENT_FINGER_UP, 0.25f, 0.5f);
        const auto samples = target.read();
        REQUIRE(samples.size() >= 3);
        CHECK(samples.back() == tap(16).back());
    }
    SUBCASE("a mouse and a pen still move during the touch") {
        for (const SDL_MouseID device : {SDL_MouseID{0}, SDL_PEN_MOUSEID}) {
            target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
            SDL_SendMouseMotion(0, target.native, device, false, 60, 40);
            target.touch(SDL_EVENT_FINGER_MOTION, 0.5f, 0.5f);
            target.touch(SDL_EVENT_FINGER_UP, 0.5f, 0.5f);
            CHECK(target.read() == std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 16, 24, 0, 0},
                                                              {KHAOZ_PLATFORM_EVENT_MOUSE_DOWN, 16, 24, 0, 0},
                                                              {KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 60, 40, 44, 16},
                                                              {KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 32, 24, 16, 0},
                                                              {KHAOZ_PLATFORM_EVENT_MOUSE_UP, 32, 24, 0, 0}});
        }
    }
    SUBCASE("the mouse goes on from the place of the finger") {
        SDL_SendMouseMotion(0, target.native, 0, false, 5, 5);
        target.read();
        CHECK(tapped(target, 48) == tap(48));
        SDL_SendMouseMotion(0, target.native, 0, false, 49, 24);
        CHECK(target.read() == std::vector<PointerSample>{{KHAOZ_PLATFORM_EVENT_MOUSE_MOVE, 49, 24, 1, 0}});
        CHECK(tapped(target, 16) == tap(16));
        SDL_SendMouseButton(0, target.native, 0, SDL_BUTTON_LEFT, true);
        SDL_SendMouseButton(0, target.native, 0, SDL_BUTTON_LEFT, false);
        CHECK(target.read() == std::vector<PointerSample>{tap(16)[1], tap(16)[2]});
    }
    SUBCASE("the system cancels the touch") {
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        target.touch(SDL_EVENT_FINGER_CANCELED, 0.25f, 0.5f);
        CHECK(target.read() == tap(16));
        CHECK(tapped(target, 32) == tap(32));
    }
    SUBCASE("the window loses the focus") {
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        CHECK(target.read().size() == 2);
        SDL_SetKeyboardFocus(nullptr);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.75f, 0.5f);
        target.touch(SDL_EVENT_FINGER_UP, 0.75f, 0.5f);
        CHECK(target.read().empty());
        // A touch that activates the window does not press, as the first click of a mouse does not.
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        SDL_SetKeyboardFocus(target.native);
        target.touch(SDL_EVENT_FINGER_UP, 0.25f, 0.5f);
        CHECK(target.read() == std::vector<PointerSample>{tap(16).front(), tap(16).back()});
        CHECK(tapped(target, 32) == tap(32));
    }
    SUBCASE("the input queue overruns") {
        target.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
        for (int i = 0; i < 1100; ++i)
            target.touch(SDL_EVENT_FINGER_MOTION, i % 2 == 0 ? 0.5f : 0.25f, 0.5f);
        pump();
        REQUIRE(target.batch.poll(target.window) == KHAOZ_ERROR_FAULTED);
        target.touch(SDL_EVENT_FINGER_MOTION, 0.75f, 0.5f);
        target.touch(SDL_EVENT_FINGER_UP, 0.75f, 0.5f);
        CHECK(target.read().empty());
        CHECK(tapped(target, 16) == tap(16));
    }
    SUBCASE("the window closes under the finger") {
        const auto close = [](TouchedWindow& touched) {
            touched.touch(SDL_EVENT_FINGER_DOWN, 0.25f, 0.5f);
            pump();
            khaoz_platform_result result{};
            REQUIRE(khaoz_platform_window_destroy(std::exchange(touched.window.handle, nullptr), &result) == KHAOZ_OK);
        };
        TouchedWindow second;
        second.open("touch, second");
        close(target);
        CHECK(tapped(second, 32, 2) == tap(32));
        close(second);
        REQUIRE(SDL_WasInit(SDL_INIT_VIDEO) == 0);
        TouchedWindow restarted;
        restarted.open("touch, restarted");
        CHECK(tapped(restarted, 32, 3) == tap(32));
    }
}

TEST_CASE("WindowAbiDisplaySleepsOutsideFullscreen") {
    select_driver();
    const auto open = [](Window& window, const char* title) {
        window.create(title);
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_show(window.handle, 0, &result) == KHAOZ_OK);
        pump();
        return SDL_GetWindowFromID(window.route(title));
    };
    const auto send = [](SDL_Window* native, SDL_EventType type) {
        REQUIRE(SDL_SendWindowEvent(native, type, 0, 0));
        pump();
    };
    Window window;
    auto* native = open(window, "display sleep");
    CHECK(SDL_ScreenSaverEnabled());

    SUBCASE("fullscreen") {
        send(native, SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        CHECK_FALSE(SDL_ScreenSaverEnabled());
        send(native, SDL_EVENT_WINDOW_MINIMIZED);
        CHECK(SDL_ScreenSaverEnabled());
        send(native, SDL_EVENT_WINDOW_RESTORED);
        CHECK_FALSE(SDL_ScreenSaverEnabled());
        send(native, SDL_EVENT_WINDOW_LEAVE_FULLSCREEN);
        CHECK(SDL_ScreenSaverEnabled());
    }
    SUBCASE("borderless") {
        ke_test_accept_borders();
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_set_bordered(window.handle, 0, &result) == KHAOZ_OK);
        CHECK_FALSE(SDL_ScreenSaverEnabled());
        send(native, SDL_EVENT_WINDOW_MINIMIZED);
        CHECK(SDL_ScreenSaverEnabled());
        send(native, SDL_EVENT_WINDOW_RESTORED);
        CHECK_FALSE(SDL_ScreenSaverEnabled());
        REQUIRE(khaoz_platform_window_set_bordered(window.handle, 1, &result) == KHAOZ_OK);
        CHECK(SDL_ScreenSaverEnabled());
    }
    SUBCASE("two windows") {
        Window other;
        auto* second = open(other, "display sleep, second");
        send(native, SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        send(second, SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        send(native, SDL_EVENT_WINDOW_LEAVE_FULLSCREEN);
        CHECK_FALSE(SDL_ScreenSaverEnabled());
        khaoz_platform_result result{};
        REQUIRE(khaoz_platform_window_destroy(std::exchange(other.handle, nullptr), &result) == KHAOZ_OK);
        CHECK(SDL_ScreenSaverEnabled());
    }
}

TEST_CASE("WindowAbiOverflowResynchronizes") {
    select_driver();
    Window window;
    Window other;
    window.create("overflow");
    other.create("other");
    const auto id = window.route("overflow");
    const auto other_id = other.route("other");
    pump();
    focus(id, true);
    key(id, SDL_SCANCODE_A, SDL_EVENT_KEY_DOWN);
    left_button_down(id, {0, 0});
    pump();

    Batch batch;
    REQUIRE(batch.poll(window) == KHAOZ_OK);
    REQUIRE(batch.result.event_count == 3);
    CHECK(batch.events[1].kind == KHAOZ_PLATFORM_EVENT_KEY_DOWN);
    CHECK(batch.events[2].kind == KHAOZ_PLATFORM_EVENT_MOUSE_DOWN);

    for (int i = 0; i < 4096; ++i)
        wheel(id);
    focus(id, false);
    focus(other_id, true);
    key(other_id, SDL_SCANCODE_C, SDL_EVENT_KEY_DOWN);
    pump();
    REQUIRE(batch.poll(window) == KHAOZ_ERROR_FAULTED);
    CHECK(batch.result.result.reason == KHAOZ_PLATFORM_REASON_OVERFLOW);
    CHECK(batch.result.event_count == 0);
    CHECK(batch.result.batch_id == 0);
    CHECK((batch.result.metrics.flags & KHAOZ_PLATFORM_WINDOW_FOCUSED) == 0);

    Batch other_batch;
    REQUIRE(other_batch.poll(other) == KHAOZ_OK);
    REQUIRE(other_batch.result.event_count == 2);
    CHECK(other_batch.events[1].kind == KHAOZ_PLATFORM_EVENT_KEY_DOWN);
    CHECK(other_batch.events[1].code == KHAOZ_PLATFORM_KEY_C);

    focus(id, true);
    key(id, SDL_SCANCODE_B, SDL_EVENT_KEY_DOWN);
    pump();
    REQUIRE(batch.poll(window) == KHAOZ_OK);
    REQUIRE(batch.result.event_count == 3);
    CHECK(batch.events[0].kind == KHAOZ_PLATFORM_EVENT_INPUT_RESET);
    CHECK(batch.events[0].code == 0);
    CHECK(batch.events[1].kind == KHAOZ_PLATFORM_EVENT_FOCUS);
    CHECK(batch.events[1].code == 1);
    CHECK(batch.events[2].kind == KHAOZ_PLATFORM_EVENT_KEY_DOWN);
    CHECK(batch.events[2].code == KHAOZ_PLATFORM_KEY_B);
}

TEST_CASE("WindowAbiControllerReconnect") {
    select_driver();
    Window first;
    Window second;
    first.create("pad first");
    second.create("pad second");
    VirtualPad pad;
    pad.attach();
    const auto previous = pad.id;
    REQUIRE(SDL_SetJoystickVirtualAxis(pad.joystick, SDL_GAMEPAD_AXIS_LEFTY, std::numeric_limits<int16_t>::min()));
    REQUIRE(SDL_SetJoystickVirtualButton(pad.joystick, SDL_GAMEPAD_BUTTON_SOUTH, true));
    pump();

    Batch batch;
    REQUIRE(batch.poll(first) == KHAOZ_OK);
    const auto find_pad = [&](SDL_JoystickID id) {
        const auto end = batch.gamepads.begin() + batch.result.gamepad_count;
        return std::find_if(batch.gamepads.begin(), end, [=](const auto& state) { return state.instance_id == id; });
    };
    auto state = find_pad(previous);
    REQUIRE(state != batch.gamepads.begin() + batch.result.gamepad_count);
    CHECK(state->buttons_down == (1u << KHAOZ_PLATFORM_GAMEPAD_BUTTON_A));
    CHECK(state->left_y == -1);

    pad.detach();
    REQUIRE(batch.poll(second) == KHAOZ_OK);
    state = find_pad(previous);
    REQUIRE(state != batch.gamepads.begin() + batch.result.gamepad_count);
    CHECK(state->left_y == -1);

    pad.attach();
    REQUIRE(pad.id != previous);
    pump();
    REQUIRE(batch.poll(first) == KHAOZ_OK);
    const auto end = batch.gamepads.begin() + batch.result.gamepad_count;
    CHECK(find_pad(previous) == end);
    state = find_pad(pad.id);
    REQUIRE(state != end);
    CHECK(state->buttons_down == 0);
    CHECK(state->left_y == 0);
}

TEST_CASE("WindowAbiClipboardCapacity") {
    select_driver();
    Window window;
    window.create("clipboard");
    khaoz_platform_result result{};
    constexpr char contents[] = "gesture \xc3\xa9";
    REQUIRE(khaoz_platform_window_clipboard_write(window.handle, contents, &result) == KHAOZ_OK);
    std::array<char, sizeof(contents)> buffer{};
    buffer.fill('!');
    uint32_t bytes = 0;
    CHECK(khaoz_platform_window_clipboard_read(window.handle, buffer.data(), static_cast<uint32_t>(buffer.size() - 1),
                                               &bytes, &result) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_CAPACITY);
    CHECK(std::ranges::all_of(buffer, [](char value) { return value == '!'; }));
    REQUIRE(bytes == buffer.size());
    REQUIRE(khaoz_platform_window_clipboard_read(window.handle, buffer.data(), bytes, &bytes, &result) == KHAOZ_OK);
    CHECK(std::string_view(buffer.data(), bytes - 1) == contents);
    CHECK(buffer.back() == '\0');
}

TEST_CASE("WindowAbiClipboardReadFailure") {
    select_driver();
    Window window;
    window.create("clipboard read");
    khaoz_platform_result result{};
    uint32_t bytes = 0;
    char clipboard = '!';
    SDL_SetError("Unrelated prior error");
    REQUIRE(khaoz_platform_window_clipboard_read(window.handle, &clipboard, 1, &bytes, &result) == KHAOZ_OK);
    CHECK(bytes == 1);
    CHECK(clipboard == '\0');

    clipboard = '!';
    ke_test_inject_clipboard_read_fault();
    CHECK(khaoz_platform_window_clipboard_read(window.handle, &clipboard, 1, &bytes, &result) == KHAOZ_ERROR_FAULTED);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_OPERATION_FAILED);
    CHECK(bytes == 0);
    CHECK(clipboard == '!');
}

#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
TEST_CASE("WindowAbiLeaseRefusesDestroy") {
    select_driver();
    PresentableWindow window;
    window.create("leased");
    auto attempt = request_lease(window.handle);
    REQUIRE(attempt.status == KHAOZ_OK);
    require_destroy_refused(window.handle);
    CHECK((SDL_WasInit(SDL_INIT_VIDEO) & SDL_INIT_VIDEO) != 0);

    khaoz_platform_result result{};
    REQUIRE(khaoz_platform_window_show(window.handle, 0, &result) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_set_size(window.handle, 80, 50, &result) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_hide(window.handle, &result) == KHAOZ_OK);
    pump();
    Batch batch;
    REQUIRE(batch.poll(window) == KHAOZ_OK);
    CHECK(batch.result.metrics.bounds.width == 80);
    key(SDL_GetWindowID(window.native), SDL_SCANCODE_B, SDL_EVENT_KEY_UP);
    pump();
    REQUIRE(batch.poll(window) == KHAOZ_OK);
    REQUIRE(batch.result.event_count == 1);
    CHECK(batch.events[0].code == KHAOZ_PLATFORM_KEY_B);
    require_destroy_refused(window.handle);

    attempt.lease.reset();
    CHECK(khaoz_platform_window_destroy(std::exchange(window.handle, nullptr), &result) == KHAOZ_OK);
    CHECK(SDL_WasInit(0) == 0);
}

TEST_CASE("WindowAbiLeaseSnapshotFollowsControls") {
    select_driver();
    LeasedWindow leased("controls");
    leased.check_next({64, 48}, false, 0);
    CHECK(leased.last.backing_scale == 1);
    leased.show();
    leased.check_next({64, 48}, true, 1);
    leased.resize(80, 50);
    leased.check_next({80, 50}, true, 1);
    leased.hide();
    leased.check_next({80, 50}, false, 1);
    leased.show();
    leased.check_next({80, 50}, true, 1);

    // A hide that a show undoes before the next read is still a change.
    leased.hide();
    leased.show();
    leased.check_next({80, 50}, true, 1);
    pump();
    leased.check_next({80, 50}, true, 0);
}

TEST_CASE("WindowAbiLeaseSnapshotCoalescesEvents") {
    select_driver();
    LeasedWindow leased("events");
    Window other;
    other.create("other events");
    leased.show();
    pump();
    leased.check_next({64, 48}, true, 1);

    const auto id = SDL_GetWindowID(leased.window.native);
    for (const auto type : {SDL_EVENT_WINDOW_RESTORED, SDL_EVENT_WINDOW_EXPOSED}) {
        CAPTURE(type);
        window_event(other.route("other events"), type);
        pump();
        leased.check_next({64, 48}, true, 0);
        window_event(id, type);
        pump();
        leased.check_next({64, 48}, true, 1);
    }
    for (int i = 0; i < 3; ++i) {
        window_event(id, SDL_EVENT_WINDOW_RESTORED);
        window_event(id, SDL_EVENT_WINDOW_EXPOSED);
    }
    leased.resize(80, 50);
    pump();
    leased.check_next({80, 50}, true, 1);
}

TEST_CASE("WindowAbiLeaseSnapshotNeedsShownPixels") {
    select_driver();
    LeasedWindow leased("pixels");
    leased.show();
    leased.check_next({64, 48}, true, 1);
    SUBCASE("minimized") {
        REQUIRE(SDL_SendWindowEvent(leased.window.native, SDL_EVENT_WINDOW_MINIMIZED, 0, 0));
        leased.check_next({64, 48}, false, 1);
        REQUIRE(SDL_SendWindowEvent(leased.window.native, SDL_EVENT_WINDOW_RESTORED, 0, 0));
        leased.check_next({64, 48}, true, 1);
    }
    SUBCASE("no pixels") {
        ke_test_set_pixel_density(leased.window.native, 0);
        leased.check_next({0, 0}, false, 1);
        ke_test_set_pixel_density(leased.window.native, 1);
        leased.check_next({64, 48}, true, 1);
    }
    SUBCASE("a new backing scale at the same pixel size") {
        leased.resize(32, 24);
        ke_test_set_pixel_density(leased.window.native, 2);
        leased.check_next({64, 48}, true, 1);
        CHECK(leased.last.backing_scale == 2);
    }
}
#endif

TEST_CASE("FullscreenSettlementEvidence") {
    using khaoz::platform::fullscreen_unsettled_after_sync;
    for (const std::string_view driver : {"cocoa", "wayland", "windows", "offscreen", "x11"}) {
        CAPTURE(driver);
        CHECK(fullscreen_unsettled_after_sync(false, false, driver));
        CHECK(fullscreen_unsettled_after_sync(true, false, driver));
        CHECK_FALSE(fullscreen_unsettled_after_sync(false, true, driver));
        CHECK(fullscreen_unsettled_after_sync(true, true, driver) == (driver == "x11"));
    }
}

TEST_CASE("VideoDriverOrder") {
    using khaoz::platform::FrameOffer;
    using khaoz::platform::video_driver_order;
    const char* order = video_driver_order(nullptr, FrameOffer::missing);
    REQUIRE(order != nullptr);
    CHECK(std::string_view(order) == "x11,wayland");
    CHECK(video_driver_order(nullptr, FrameOffer::offered) == nullptr);
    CHECK(video_driver_order(nullptr, FrameOffer::unknown) == nullptr);
    for (const char* chosen : {"wayland", "x11", "no such driver", ""}) {
        CAPTURE(chosen);
        CHECK(video_driver_order(chosen, FrameOffer::missing) == nullptr);
    }
}

TEST_CASE("WindowAbiDesktopDriverChoice") {
    const char* driver = SDL_getenv("KE_NATIVE_DESKTOP_TEST_DRIVER");
    REQUIRE(driver != nullptr);
    Window window;
    window.create("desktop driver choice");
    const auto text = [](const char* value) { return std::string_view(value == nullptr ? "" : value); };
    CHECK(text(SDL_GetCurrentVideoDriver()) == text(driver));
    CHECK(text(SDL_GetHint(SDL_HINT_VIDEO_DRIVER)) == text(SDL_getenv("KE_NATIVE_DESKTOP_TEST_ORDER")));
}

TEST_CASE("WindowAbiDesktopDriver") {
    const char* driver = SDL_getenv("KE_NATIVE_DESKTOP_TEST_DRIVER");
    REQUIRE(driver != nullptr);
    select_driver(driver);
    Window target;
    Window other;
    target.create("desktop gesture target");
    other.create("desktop gesture other");
    const std::string_view name(driver);
    CHECK(std::string_view(SDL_GetCurrentVideoDriver()) == name);

    khaoz_platform_native_handles handles{};
    REQUIRE(khaoz_platform_window_native_handles(target.handle, &handles) == KHAOZ_OK);
    CHECK(handles.window != nullptr);
#if defined(KHAOZ_PLATFORM_WINDOW_LEASE)
    check_desktop_lease(target, handles, name);
#endif
    if (name == "x11" || name == "wayland") {
        const uint32_t kind = name == "x11" ? KHAOZ_PLATFORM_WINDOW_KIND_X11 : KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND;
        CHECK(handles.kind == kind);
        CHECK(handles.display != nullptr);
        SDL_Event wheel{};
        wheel.wheel.type = SDL_EVENT_MOUSE_WHEEL;
        wheel.wheel.windowID = target.route("desktop gesture target");
        wheel.wheel.y = 0.5f;
        REQUIRE(SDL_PushEvent(&wheel));
        pump();
        Batch<> batch;
        REQUIRE(batch.poll(target) == KHAOZ_OK);
        const auto events = std::span(batch.events).first(batch.result.event_count);
        const auto sample =
            std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_WHEEL}, &khaoz_platform_event::kind);
        REQUIRE(sample != events.end());
        CHECK(sample->code == KHAOZ_PLATFORM_WHEEL_FALLBACK_GESTURE);
        CHECK(sample->dy == 0.5f);
    }
    khaoz_platform_gesture_status status{};
    REQUIRE(khaoz_platform_window_gesture_status(target.handle, &status) == KHAOZ_OK);
    CHECK(status.failure == KHAOZ_PLATFORM_GESTURE_FAILURE_NONE);
    CHECK(status.installed == (name == "cocoa" || name == "windows" ? 1u : 0u));

    khaoz_platform_gesture_status wrong_owner{};
    khaoz_status wrong_thread = KHAOZ_OK;
    std::thread thread([&] { wrong_thread = khaoz_platform_window_detach_gestures(target.handle, &wrong_owner); });
    thread.join();
    CHECK(wrong_thread == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(wrong_owner.result.reason == KHAOZ_PLATFORM_REASON_WRONG_OWNER);

#ifdef _WIN32
    const HWND hwnd = static_cast<HWND>(handles.window);
    REQUIRE(SDL_SetKeyboardFocus(SDL_GetWindowFromID(target.route("desktop gesture target"))));
    POINT anchor{23, 29};
    REQUIRE(ClientToScreen(hwnd, &anchor) != 0);
    const LPARAM coords = MAKELPARAM(anchor.x, anchor.y);
    SendMessageW(hwnd, WM_MOUSEHWHEEL, MAKEWPARAM(MK_CONTROL, WHEEL_DELTA / 2), coords);
    pump();
    Batch<> batch;
    REQUIRE(batch.poll(target) == KHAOZ_OK);
    const auto events = std::span(batch.events).first(batch.result.event_count);
    const auto samples =
        std::ranges::count(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind);
    REQUIRE(samples == 1);
    const auto gesture = std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind);
    CHECK(gesture->gesture_source == KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY);
    CHECK(gesture->x == 23.0f);
    CHECK(gesture->y == 29.0f);
    CHECK(gesture->dx == -0.5f);
    const auto wheel = std::ranges::find(events, uint32_t{KHAOZ_PLATFORM_EVENT_WHEEL}, &khaoz_platform_event::kind);
    REQUIRE(wheel != events.end());
    CHECK(wheel->code == KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE);
    CHECK(wheel->dx != 0.0f);

    REQUIRE(batch.poll(other) == KHAOZ_OK);
    CHECK(std::ranges::none_of(std::span(batch.events).first(batch.result.event_count), [](const auto& event) {
        return event.kind == KHAOZ_PLATFORM_EVENT_GESTURE || event.kind == KHAOZ_PLATFORM_EVENT_WHEEL;
    }));
#endif

    REQUIRE(khaoz_platform_window_detach_gestures(target.handle, &status) == KHAOZ_OK);
    CHECK(status.installed == 0);
    CHECK(status.failure == KHAOZ_PLATFORM_GESTURE_FAILURE_NONE);
    REQUIRE(khaoz_platform_window_detach_gestures(target.handle, &status) == KHAOZ_OK);
    REQUIRE(khaoz_platform_window_gesture_status(other.handle, &status) == KHAOZ_OK);
    CHECK(status.installed == (name == "cocoa" || name == "windows" ? 1u : 0u));

#ifdef _WIN32
    SendMessageW(hwnd, WM_MOUSEHWHEEL, MAKEWPARAM(MK_CONTROL, WHEEL_DELTA / 2), coords);
    pump();
    REQUIRE(batch.poll(target) == KHAOZ_OK);
    const auto after = std::span(batch.events).first(batch.result.event_count);
    REQUIRE(std::ranges::count(after, uint32_t{KHAOZ_PLATFORM_EVENT_GESTURE}, &khaoz_platform_event::kind) == 0);
    const auto fallback = std::ranges::find(after, uint32_t{KHAOZ_PLATFORM_EVENT_WHEEL}, &khaoz_platform_event::kind);
    REQUIRE(fallback != after.end());
    CHECK(fallback->code == KHAOZ_PLATFORM_WHEEL_FALLBACK_GESTURE);
#endif
}

TEST_SUITE_END();
