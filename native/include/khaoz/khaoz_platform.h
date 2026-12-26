#ifndef KHAOZ_PLATFORM_H
#define KHAOZ_PLATFORM_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_PLATFORM_RECORD_VERSION 1u

typedef struct khaoz_platform_window khaoz_platform_window;

enum khaoz_platform_reason {
    KHAOZ_PLATFORM_REASON_NONE = 0,
    KHAOZ_PLATFORM_REASON_NO_VIDEO_DRIVER = 1,
    KHAOZ_PLATFORM_REASON_NO_DISPLAY = 2,
    KHAOZ_PLATFORM_REASON_OVERFLOW = 3,
    KHAOZ_PLATFORM_REASON_CAPACITY = 4,
    KHAOZ_PLATFORM_REASON_WRONG_OWNER = 5,
    KHAOZ_PLATFORM_REASON_STALE_HANDLE = 6,
    KHAOZ_PLATFORM_REASON_OPERATION_FAILED = 7,
    KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES = 8,
    KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED = 9,
    KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS = 10,
    KHAOZ_PLATFORM_REASON_WINDOW_LEASED = 11
};

enum khaoz_platform_window_kind {
    KHAOZ_PLATFORM_WINDOW_KIND_NONE = 0,
    KHAOZ_PLATFORM_WINDOW_KIND_COCOA = 1,
    KHAOZ_PLATFORM_WINDOW_KIND_WIN32 = 2,
    KHAOZ_PLATFORM_WINDOW_KIND_X11 = 3,
    KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND = 4
};

enum khaoz_platform_key {
    KHAOZ_PLATFORM_KEY_NONE = 0,
    KHAOZ_PLATFORM_KEY_A = 1,
    KHAOZ_PLATFORM_KEY_B = 2,
    KHAOZ_PLATFORM_KEY_C = 3,
    KHAOZ_PLATFORM_KEY_D = 4,
    KHAOZ_PLATFORM_KEY_E = 5,
    KHAOZ_PLATFORM_KEY_F = 6,
    KHAOZ_PLATFORM_KEY_G = 7,
    KHAOZ_PLATFORM_KEY_H = 8,
    KHAOZ_PLATFORM_KEY_I = 9,
    KHAOZ_PLATFORM_KEY_J = 10,
    KHAOZ_PLATFORM_KEY_K = 11,
    KHAOZ_PLATFORM_KEY_L = 12,
    KHAOZ_PLATFORM_KEY_M = 13,
    KHAOZ_PLATFORM_KEY_N = 14,
    KHAOZ_PLATFORM_KEY_O = 15,
    KHAOZ_PLATFORM_KEY_P = 16,
    KHAOZ_PLATFORM_KEY_Q = 17,
    KHAOZ_PLATFORM_KEY_R = 18,
    KHAOZ_PLATFORM_KEY_S = 19,
    KHAOZ_PLATFORM_KEY_T = 20,
    KHAOZ_PLATFORM_KEY_U = 21,
    KHAOZ_PLATFORM_KEY_V = 22,
    KHAOZ_PLATFORM_KEY_W = 23,
    KHAOZ_PLATFORM_KEY_X = 24,
    KHAOZ_PLATFORM_KEY_Y = 25,
    KHAOZ_PLATFORM_KEY_Z = 26,
    KHAOZ_PLATFORM_KEY_D0 = 27,
    KHAOZ_PLATFORM_KEY_D1 = 28,
    KHAOZ_PLATFORM_KEY_D2 = 29,
    KHAOZ_PLATFORM_KEY_D3 = 30,
    KHAOZ_PLATFORM_KEY_D4 = 31,
    KHAOZ_PLATFORM_KEY_D5 = 32,
    KHAOZ_PLATFORM_KEY_D6 = 33,
    KHAOZ_PLATFORM_KEY_D7 = 34,
    KHAOZ_PLATFORM_KEY_D8 = 35,
    KHAOZ_PLATFORM_KEY_D9 = 36,
    KHAOZ_PLATFORM_KEY_F1 = 37,
    KHAOZ_PLATFORM_KEY_F2 = 38,
    KHAOZ_PLATFORM_KEY_F3 = 39,
    KHAOZ_PLATFORM_KEY_F4 = 40,
    KHAOZ_PLATFORM_KEY_F5 = 41,
    KHAOZ_PLATFORM_KEY_F6 = 42,
    KHAOZ_PLATFORM_KEY_F7 = 43,
    KHAOZ_PLATFORM_KEY_F8 = 44,
    KHAOZ_PLATFORM_KEY_F9 = 45,
    KHAOZ_PLATFORM_KEY_F10 = 46,
    KHAOZ_PLATFORM_KEY_F11 = 47,
    KHAOZ_PLATFORM_KEY_F12 = 48,
    KHAOZ_PLATFORM_KEY_UP = 49,
    KHAOZ_PLATFORM_KEY_DOWN = 50,
    KHAOZ_PLATFORM_KEY_LEFT = 51,
    KHAOZ_PLATFORM_KEY_RIGHT = 52,
    KHAOZ_PLATFORM_KEY_SPACE = 53,
    KHAOZ_PLATFORM_KEY_ENTER = 54,
    KHAOZ_PLATFORM_KEY_ESCAPE = 55,
    KHAOZ_PLATFORM_KEY_TAB = 56,
    KHAOZ_PLATFORM_KEY_BACKSPACE = 57,
    KHAOZ_PLATFORM_KEY_DELETE = 58,
    KHAOZ_PLATFORM_KEY_INSERT = 59,
    KHAOZ_PLATFORM_KEY_HOME = 60,
    KHAOZ_PLATFORM_KEY_END = 61,
    KHAOZ_PLATFORM_KEY_PAGE_UP = 62,
    KHAOZ_PLATFORM_KEY_PAGE_DOWN = 63,
    KHAOZ_PLATFORM_KEY_LEFT_SHIFT = 64,
    KHAOZ_PLATFORM_KEY_RIGHT_SHIFT = 65,
    KHAOZ_PLATFORM_KEY_LEFT_CONTROL = 66,
    KHAOZ_PLATFORM_KEY_RIGHT_CONTROL = 67,
    KHAOZ_PLATFORM_KEY_LEFT_ALT = 68,
    KHAOZ_PLATFORM_KEY_RIGHT_ALT = 69,
    KHAOZ_PLATFORM_KEY_LEFT_SUPER = 70,
    KHAOZ_PLATFORM_KEY_RIGHT_SUPER = 71,
    KHAOZ_PLATFORM_KEY_MINUS = 72,
    KHAOZ_PLATFORM_KEY_EQUALS = 73,
    KHAOZ_PLATFORM_KEY_LEFT_BRACKET = 74,
    KHAOZ_PLATFORM_KEY_RIGHT_BRACKET = 75,
    KHAOZ_PLATFORM_KEY_BACKSLASH = 76,
    KHAOZ_PLATFORM_KEY_SEMICOLON = 77,
    KHAOZ_PLATFORM_KEY_APOSTROPHE = 78,
    KHAOZ_PLATFORM_KEY_COMMA = 79,
    KHAOZ_PLATFORM_KEY_PERIOD = 80,
    KHAOZ_PLATFORM_KEY_SLASH = 81,
    KHAOZ_PLATFORM_KEY_GRAVE = 82,
    KHAOZ_PLATFORM_KEY_KEYPAD_0 = 83,
    KHAOZ_PLATFORM_KEY_KEYPAD_1 = 84,
    KHAOZ_PLATFORM_KEY_KEYPAD_2 = 85,
    KHAOZ_PLATFORM_KEY_KEYPAD_3 = 86,
    KHAOZ_PLATFORM_KEY_KEYPAD_4 = 87,
    KHAOZ_PLATFORM_KEY_KEYPAD_5 = 88,
    KHAOZ_PLATFORM_KEY_KEYPAD_6 = 89,
    KHAOZ_PLATFORM_KEY_KEYPAD_7 = 90,
    KHAOZ_PLATFORM_KEY_KEYPAD_8 = 91,
    KHAOZ_PLATFORM_KEY_KEYPAD_9 = 92,
    KHAOZ_PLATFORM_KEY_KEYPAD_DECIMAL = 93,
    KHAOZ_PLATFORM_KEY_KEYPAD_ADD = 94,
    KHAOZ_PLATFORM_KEY_KEYPAD_SUBTRACT = 95,
    KHAOZ_PLATFORM_KEY_KEYPAD_MULTIPLY = 96,
    KHAOZ_PLATFORM_KEY_KEYPAD_DIVIDE = 97,
    KHAOZ_PLATFORM_KEY_KEYPAD_EQUAL = 98
};

enum khaoz_platform_mouse_button {
    KHAOZ_PLATFORM_MOUSE_BUTTON_LEFT = 0,
    KHAOZ_PLATFORM_MOUSE_BUTTON_MIDDLE = 1,
    KHAOZ_PLATFORM_MOUSE_BUTTON_RIGHT = 2,
    KHAOZ_PLATFORM_MOUSE_BUTTON_X1 = 3,
    KHAOZ_PLATFORM_MOUSE_BUTTON_X2 = 4
};

enum khaoz_platform_gamepad_button {
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_A = 0,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_B = 1,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_X = 2,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_Y = 3,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_LEFT_SHOULDER = 4,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_RIGHT_SHOULDER = 5,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_BACK = 6,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_START = 7,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_GUIDE = 8,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_LEFT_STICK = 9,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_RIGHT_STICK = 10,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_UP = 11,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_DOWN = 12,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_LEFT = 13,
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_RIGHT = 14
};

enum khaoz_platform_event_kind {
    KHAOZ_PLATFORM_EVENT_NONE = 0,
    KHAOZ_PLATFORM_EVENT_KEY_DOWN = 1,
    KHAOZ_PLATFORM_EVENT_KEY_UP = 2,
    KHAOZ_PLATFORM_EVENT_KEY_REPEAT = 3,
    KHAOZ_PLATFORM_EVENT_TEXT = 4,
    KHAOZ_PLATFORM_EVENT_MOUSE_DOWN = 5,
    KHAOZ_PLATFORM_EVENT_MOUSE_UP = 6,
    KHAOZ_PLATFORM_EVENT_MOUSE_MOVE = 7,
    KHAOZ_PLATFORM_EVENT_WHEEL = 8,
    KHAOZ_PLATFORM_EVENT_FOCUS = 9,
    KHAOZ_PLATFORM_EVENT_CAPTURE = 10,
    KHAOZ_PLATFORM_EVENT_CLOSE = 11,
    KHAOZ_PLATFORM_EVENT_INPUT_RESET = 12,
    KHAOZ_PLATFORM_EVENT_GESTURE = 13
};

enum khaoz_platform_wheel_delivery {
    KHAOZ_PLATFORM_WHEEL_FALLBACK_GESTURE = 0,
    KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE = 1
};

enum khaoz_platform_gesture_failure {
    KHAOZ_PLATFORM_GESTURE_FAILURE_NONE = 0,
    KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL = 1,
    KHAOZ_PLATFORM_GESTURE_FAILURE_REMOVE = 2,
    KHAOZ_PLATFORM_GESTURE_FAILURE_CALLBACK = 3
};

enum khaoz_platform_gesture_kind {
    KHAOZ_PLATFORM_GESTURE_WHEEL = 0,
    KHAOZ_PLATFORM_GESTURE_PRECISE_SCROLL = 1,
    KHAOZ_PLATFORM_GESTURE_MAGNIFY = 2
};

enum khaoz_platform_gesture_phase {
    KHAOZ_PLATFORM_GESTURE_PHASE_NONE = 0,
    KHAOZ_PLATFORM_GESTURE_PHASE_BEGAN = 1,
    KHAOZ_PLATFORM_GESTURE_PHASE_CHANGED = 2,
    KHAOZ_PLATFORM_GESTURE_PHASE_ENDED = 3,
    KHAOZ_PLATFORM_GESTURE_PHASE_CANCELLED = 4
};

enum khaoz_platform_gesture_source {
    KHAOZ_PLATFORM_GESTURE_SOURCE_UNKNOWN_WHEEL = 0,
    KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE = 1,
    KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY = 2,
    KHAOZ_PLATFORM_GESTURE_SOURCE_SYNTHETIC = 3
};

enum khaoz_platform_modifier {
    KHAOZ_PLATFORM_MOD_SHIFT = 1,
    KHAOZ_PLATFORM_MOD_CONTROL = 2,
    KHAOZ_PLATFORM_MOD_ALT = 4,
    KHAOZ_PLATFORM_MOD_SUPER = 8
};

enum khaoz_platform_window_flag {
    KHAOZ_PLATFORM_WINDOW_FOCUSED = 1,
    KHAOZ_PLATFORM_WINDOW_MINIMIZED = 2,
    KHAOZ_PLATFORM_WINDOW_VISIBLE = 4,
    KHAOZ_PLATFORM_WINDOW_CAPTURED = 8,
    KHAOZ_PLATFORM_WINDOW_TEXT_AVAILABLE = 16,
    KHAOZ_PLATFORM_WINDOW_POINTER_VALID = 32,
    KHAOZ_PLATFORM_WINDOW_CLOSE_REQUESTED = 64,
    KHAOZ_PLATFORM_WINDOW_FULLSCREEN = 128,
    KHAOZ_PLATFORM_WINDOW_FULLSCREEN_UNSETTLED = 256,
    KHAOZ_PLATFORM_WINDOW_MAXIMIZED = 512
};

typedef struct khaoz_platform_result {
    uint32_t reason;
} khaoz_platform_result;

typedef struct khaoz_platform_native_handles {
    khaoz_platform_result result;
    uint32_t kind;
    void* window;
    void* display;
} khaoz_platform_native_handles;

typedef struct khaoz_platform_gesture_status {
    khaoz_platform_result result;
    uint32_t installed;
    uint32_t failure;
} khaoz_platform_gesture_status;

typedef struct khaoz_platform_icon_image {
    const uint8_t* rgba;
    int32_t width;
    int32_t height;
    uint32_t byte_count;
} khaoz_platform_icon_image;

typedef struct khaoz_platform_icon_set {
    uint32_t size;
    uint32_t version;
    const khaoz_platform_icon_image* images;
    uint32_t image_count;
} khaoz_platform_icon_set;

typedef struct khaoz_platform_window_settings {
    uint32_t size;
    uint32_t version;
    const char* title;
    int32_t width;
    int32_t height;
} khaoz_platform_window_settings;

typedef struct khaoz_platform_rect {
    int32_t x;
    int32_t y;
    int32_t width;
    int32_t height;
} khaoz_platform_rect;

typedef struct khaoz_platform_display {
    khaoz_platform_result result;
    uint32_t display_id;
    khaoz_platform_rect bounds;
    khaoz_platform_rect usable_bounds;
    float content_scale;
    float coordinates_per_point;
    float refresh_hz;
    uint32_t name_bytes;
} khaoz_platform_display;

typedef struct khaoz_platform_metrics {
    khaoz_platform_rect bounds;
    int32_t drawable_width;
    int32_t drawable_height;
    float content_scale_x;
    float content_scale_y;
    float pointer_x;
    float pointer_y;
    uint32_t display_id;
    uint32_t flags;
} khaoz_platform_metrics;

/* Positions use window coordinates and pixel scales convert to framebuffer pixels. */
/* Text ranges exclude NUL. Wheel records use khaoz_platform_wheel_delivery in code. */
typedef struct khaoz_platform_event {
    uint32_t kind;
    uint32_t code;
    uint32_t modifiers;
    uint32_t gesture_phase;
    uint32_t gesture_source;
    float x;
    float y;
    float dx;
    float dy;
    float pixel_scale_x;
    float pixel_scale_y;
    float scale_factor;
    uint32_t momentum;
    uint32_t text_offset;
    uint32_t text_bytes;
} khaoz_platform_event;

/* Gamepad button bits use engine button IDs, Y is positive down, and triggers span zero to one. */
typedef struct khaoz_platform_gamepad {
    uint32_t instance_id;
    uint32_t buttons_down;
    float left_x;
    float left_y;
    float right_x;
    float right_y;
    float left_trigger;
    float right_trigger;
} khaoz_platform_gamepad;

typedef struct khaoz_platform_poll_request {
    uint32_t size;
    uint32_t version;
    uint64_t batch_id;
    khaoz_platform_event* events;
    khaoz_platform_gamepad* gamepads;
    char* text;
    uint32_t event_capacity;
    uint32_t gamepad_capacity;
    uint32_t text_capacity;
} khaoz_platform_poll_request;

typedef struct khaoz_platform_poll_result {
    khaoz_platform_result result;
    uint32_t event_count;
    uint32_t gamepad_count;
    uint32_t text_bytes;
    uint64_t batch_id;
    khaoz_platform_metrics metrics;
} khaoz_platform_poll_result;

/* Create a hidden window on the UI owner thread with committed UTF-8 text enabled on focus. */
/* A GPU device can open on the window before or after a pump, and again after an earlier device closes. An open can */
/* be refused when the host gave the Cocoa content view a layer, mask or sublayer. See native/README.md. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_create(const khaoz_platform_window_settings* settings,
                                                               khaoz_platform_window** window,
                                                               khaoz_platform_result* result);
/* Refuses with WINDOW_LEASED and changes nothing while a GPU device leases the window. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_destroy(khaoz_platform_window* window,
                                                                khaoz_platform_result* result);

/* Pump once per host iteration on the UI owner thread. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_pump(khaoz_platform_result* result);

/* A fresh poll uses ID zero. A capacity refusal copies nothing and returns the retained batch ID. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_poll(khaoz_platform_window* window,
                                                             const khaoz_platform_poll_request* request,
                                                             khaoz_platform_poll_result* result);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_metrics(khaoz_platform_window* window,
                                                                khaoz_platform_metrics* metrics,
                                                                khaoz_platform_result* result);
/* Borrow presentation handles on the owner thread, valid only while the platform window is live. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_native_handles(khaoz_platform_window* window,
                                                                       khaoz_platform_native_handles* handles);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_show(khaoz_platform_window* window, uint32_t activate,
                                                             khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_hide(khaoz_platform_window* window,
                                                             khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_position(khaoz_platform_window* window, int32_t x,
                                                                     int32_t y, khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_size(khaoz_platform_window* window, int32_t width,
                                                                 int32_t height, khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_title(khaoz_platform_window* window, const char* title,
                                                                  khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_focus(khaoz_platform_window* window,
                                                              khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_minimize(khaoz_platform_window* window,
                                                                 khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_restore(khaoz_platform_window* window,
                                                                khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_bordered(khaoz_platform_window* window, uint32_t bordered,
                                                                     khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_fullscreen(khaoz_platform_window* window,
                                                                       uint32_t fullscreen,
                                                                       khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_capture(khaoz_platform_window* window, uint32_t captured,
                                                                    khaoz_platform_result* result);

/* Report attachment and the first hook failure. Detach is idempotent and also runs on destroy. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_gesture_status(khaoz_platform_window* window,
                                                                       khaoz_platform_gesture_status* status);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_detach_gestures(khaoz_platform_window* window,
                                                                        khaoz_platform_gesture_status* status);

/* Text is UTF-8 and NUL-terminated. The read count includes NUL. Capacity refusal copies nothing. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_clipboard_read(khaoz_platform_window* window, char* text,
                                                                       uint32_t capacity, uint32_t* required,
                                                                       khaoz_platform_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_clipboard_write(khaoz_platform_window* window, const char* text,
                                                                        khaoz_platform_result* result);

/* Apply tightly packed RGBA8 window icons on Win32 and X11. Other drivers leave the icon unchanged. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_set_icon(khaoz_platform_window* window,
                                                                 const khaoz_platform_icon_set* icons,
                                                                 khaoz_platform_result* result);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_displays(khaoz_platform_window* window, uint32_t* display_ids,
                                                                 uint32_t capacity, uint32_t* required,
                                                                 khaoz_platform_result* result);

/* Query a live window, with display ID zero selecting the primary display. Before the first window, size is (0, 0). */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_window_display(khaoz_platform_window* window, uint32_t display_id,
                                                                char* name, uint32_t capacity,
                                                                khaoz_platform_display* display);

/* Show an error box and block until it is closed. Needs no window and takes the UI owner thread. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_platform_message_box_show(const char* title, const char* text,
                                                                  khaoz_platform_result* result);

#ifdef __cplusplus
}
#endif

#endif
