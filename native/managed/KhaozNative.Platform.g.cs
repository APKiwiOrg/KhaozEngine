using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_platform_window
{
}

internal enum khaoz_platform_reason
{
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
    KHAOZ_PLATFORM_REASON_WINDOW_LEASED = 11,
}

internal enum khaoz_platform_window_kind
{
    KHAOZ_PLATFORM_WINDOW_KIND_NONE = 0,
    KHAOZ_PLATFORM_WINDOW_KIND_COCOA = 1,
    KHAOZ_PLATFORM_WINDOW_KIND_WIN32 = 2,
    KHAOZ_PLATFORM_WINDOW_KIND_X11 = 3,
    KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND = 4,
}

internal enum khaoz_platform_key
{
    KHAOZ_PLATFORM_KEY_NONE = 0,
    KHAOZ_PLATFORM_KEY_A = 1,
    KHAOZ_PLATFORM_KEY_B = 2,
    KHAOZ_PLATFORM_KEY_C = 3,
    KHAOZ_PLATFORM_KEY_D = 4,
    KHAOZ_PLATFORM_KEY_E = 5,
    KHAOZ_PLATFORM_KEY_F = 6,
    KHAOZ_PLATFORM_KEY_G = 7,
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
    KHAOZ_PLATFORM_KEY_KEYPAD_EQUAL = 98,
}

internal enum khaoz_platform_mouse_button
{
    KHAOZ_PLATFORM_MOUSE_BUTTON_LEFT = 0,
    KHAOZ_PLATFORM_MOUSE_BUTTON_MIDDLE = 1,
    KHAOZ_PLATFORM_MOUSE_BUTTON_RIGHT = 2,
    KHAOZ_PLATFORM_MOUSE_BUTTON_X1 = 3,
    KHAOZ_PLATFORM_MOUSE_BUTTON_X2 = 4,
}

internal enum khaoz_platform_gamepad_button
{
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
    KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_RIGHT = 14,
}

internal enum khaoz_platform_event_kind
{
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
    KHAOZ_PLATFORM_EVENT_GESTURE = 13,
}

internal enum khaoz_platform_wheel_delivery
{
    KHAOZ_PLATFORM_WHEEL_FALLBACK_GESTURE = 0,
    KHAOZ_PLATFORM_WHEEL_NATIVE_GESTURE = 1,
}

internal enum khaoz_platform_gesture_failure
{
    KHAOZ_PLATFORM_GESTURE_FAILURE_NONE = 0,
    KHAOZ_PLATFORM_GESTURE_FAILURE_INSTALL = 1,
    KHAOZ_PLATFORM_GESTURE_FAILURE_REMOVE = 2,
    KHAOZ_PLATFORM_GESTURE_FAILURE_CALLBACK = 3,
}

internal enum khaoz_platform_gesture_kind
{
    KHAOZ_PLATFORM_GESTURE_WHEEL = 0,
    KHAOZ_PLATFORM_GESTURE_PRECISE_SCROLL = 1,
    KHAOZ_PLATFORM_GESTURE_MAGNIFY = 2,
}

internal enum khaoz_platform_gesture_phase
{
    KHAOZ_PLATFORM_GESTURE_PHASE_NONE = 0,
    KHAOZ_PLATFORM_GESTURE_PHASE_BEGAN = 1,
    KHAOZ_PLATFORM_GESTURE_PHASE_CHANGED = 2,
    KHAOZ_PLATFORM_GESTURE_PHASE_ENDED = 3,
    KHAOZ_PLATFORM_GESTURE_PHASE_CANCELLED = 4,
}

internal enum khaoz_platform_gesture_source
{
    KHAOZ_PLATFORM_GESTURE_SOURCE_UNKNOWN_WHEEL = 0,
    KHAOZ_PLATFORM_GESTURE_SOURCE_MACOS_NATIVE = 1,
    KHAOZ_PLATFORM_GESTURE_SOURCE_MODIFIER_WHEEL_COMPATIBILITY = 2,
    KHAOZ_PLATFORM_GESTURE_SOURCE_SYNTHETIC = 3,
}

internal enum khaoz_platform_modifier
{
    KHAOZ_PLATFORM_MOD_SHIFT = 1,
    KHAOZ_PLATFORM_MOD_CONTROL = 2,
    KHAOZ_PLATFORM_MOD_ALT = 4,
    KHAOZ_PLATFORM_MOD_SUPER = 8,
}

internal enum khaoz_platform_window_flag
{
    KHAOZ_PLATFORM_WINDOW_FOCUSED = 1,
    KHAOZ_PLATFORM_WINDOW_MINIMIZED = 2,
    KHAOZ_PLATFORM_WINDOW_VISIBLE = 4,
    KHAOZ_PLATFORM_WINDOW_CAPTURED = 8,
    KHAOZ_PLATFORM_WINDOW_TEXT_AVAILABLE = 16,
    KHAOZ_PLATFORM_WINDOW_POINTER_VALID = 32,
    KHAOZ_PLATFORM_WINDOW_CLOSE_REQUESTED = 64,
    KHAOZ_PLATFORM_WINDOW_FULLSCREEN = 128,
    KHAOZ_PLATFORM_WINDOW_FULLSCREEN_UNSETTLED = 256,
    KHAOZ_PLATFORM_WINDOW_MAXIMIZED = 512,
}

internal partial struct khaoz_platform_result
{
    [NativeTypeName("uint32_t")]
    public uint reason;
}

internal unsafe partial struct khaoz_platform_native_handles
{
    public khaoz_platform_result result;

    [NativeTypeName("uint32_t")]
    public uint kind;

    public void* window;

    public void* display;
}

internal partial struct khaoz_platform_gesture_status
{
    public khaoz_platform_result result;

    [NativeTypeName("uint32_t")]
    public uint installed;

    [NativeTypeName("uint32_t")]
    public uint failure;
}

internal unsafe partial struct khaoz_platform_icon_image
{
    [NativeTypeName("const uint8_t *")]
    public byte* rgba;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    [NativeTypeName("uint32_t")]
    public uint byte_count;
}

internal unsafe partial struct khaoz_platform_icon_set
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_platform_icon_image *")]
    public khaoz_platform_icon_image* images;

    [NativeTypeName("uint32_t")]
    public uint image_count;
}

internal unsafe partial struct khaoz_platform_window_settings
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const char *")]
    public sbyte* title;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;
}

internal partial struct khaoz_platform_rect
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int y;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;
}

internal partial struct khaoz_platform_display
{
    public khaoz_platform_result result;

    [NativeTypeName("uint32_t")]
    public uint display_id;

    public khaoz_platform_rect bounds;

    public khaoz_platform_rect usable_bounds;

    public float content_scale;

    public float coordinates_per_point;

    public float refresh_hz;

    [NativeTypeName("uint32_t")]
    public uint name_bytes;
}

internal partial struct khaoz_platform_metrics
{
    public khaoz_platform_rect bounds;

    [NativeTypeName("int32_t")]
    public int drawable_width;

    [NativeTypeName("int32_t")]
    public int drawable_height;

    public float content_scale_x;

    public float content_scale_y;

    public float pointer_x;

    public float pointer_y;

    [NativeTypeName("uint32_t")]
    public uint display_id;

    [NativeTypeName("uint32_t")]
    public uint flags;
}

internal partial struct khaoz_platform_event
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint code;

    [NativeTypeName("uint32_t")]
    public uint modifiers;

    [NativeTypeName("uint32_t")]
    public uint gesture_phase;

    [NativeTypeName("uint32_t")]
    public uint gesture_source;

    public float x;

    public float y;

    public float dx;

    public float dy;

    public float pixel_scale_x;

    public float pixel_scale_y;

    public float scale_factor;

    [NativeTypeName("uint32_t")]
    public uint momentum;

    [NativeTypeName("uint32_t")]
    public uint text_offset;

    [NativeTypeName("uint32_t")]
    public uint text_bytes;
}

internal partial struct khaoz_platform_gamepad
{
    [NativeTypeName("uint32_t")]
    public uint instance_id;

    [NativeTypeName("uint32_t")]
    public uint buttons_down;

    public float left_x;

    public float left_y;

    public float right_x;

    public float right_y;

    public float left_trigger;

    public float right_trigger;
}

internal unsafe partial struct khaoz_platform_poll_request
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint64_t")]
    public ulong batch_id;

    public khaoz_platform_event* events;

    public khaoz_platform_gamepad* gamepads;

    [NativeTypeName("char *")]
    public sbyte* text;

    [NativeTypeName("uint32_t")]
    public uint event_capacity;

    [NativeTypeName("uint32_t")]
    public uint gamepad_capacity;

    [NativeTypeName("uint32_t")]
    public uint text_capacity;
}

internal partial struct khaoz_platform_poll_result
{
    public khaoz_platform_result result;

    [NativeTypeName("uint32_t")]
    public uint event_count;

    [NativeTypeName("uint32_t")]
    public uint gamepad_count;

    [NativeTypeName("uint32_t")]
    public uint text_bytes;

    [NativeTypeName("uint64_t")]
    public ulong batch_id;

    public khaoz_platform_metrics metrics;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_create([NativeTypeName("const khaoz_platform_window_settings *")] khaoz_platform_window_settings* settings, khaoz_platform_window** window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_destroy(khaoz_platform_window* window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_pump(khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_poll(khaoz_platform_window* window, [NativeTypeName("const khaoz_platform_poll_request *")] khaoz_platform_poll_request* request, khaoz_platform_poll_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_metrics(khaoz_platform_window* window, khaoz_platform_metrics* metrics, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_native_handles(khaoz_platform_window* window, khaoz_platform_native_handles* handles);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_show(khaoz_platform_window* window, [NativeTypeName("uint32_t")] uint activate, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_hide(khaoz_platform_window* window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_position(khaoz_platform_window* window, [NativeTypeName("int32_t")] int x, [NativeTypeName("int32_t")] int y, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_size(khaoz_platform_window* window, [NativeTypeName("int32_t")] int width, [NativeTypeName("int32_t")] int height, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_title(khaoz_platform_window* window, [NativeTypeName("const char *")] sbyte* title, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_focus(khaoz_platform_window* window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_minimize(khaoz_platform_window* window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_restore(khaoz_platform_window* window, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_bordered(khaoz_platform_window* window, [NativeTypeName("uint32_t")] uint bordered, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_fullscreen(khaoz_platform_window* window, [NativeTypeName("uint32_t")] uint fullscreen, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_capture(khaoz_platform_window* window, [NativeTypeName("uint32_t")] uint captured, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_gesture_status(khaoz_platform_window* window, khaoz_platform_gesture_status* status);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_detach_gestures(khaoz_platform_window* window, khaoz_platform_gesture_status* status);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_clipboard_read(khaoz_platform_window* window, [NativeTypeName("char *")] sbyte* text, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_clipboard_write(khaoz_platform_window* window, [NativeTypeName("const char *")] sbyte* text, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_set_icon(khaoz_platform_window* window, [NativeTypeName("const khaoz_platform_icon_set *")] khaoz_platform_icon_set* icons, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_displays(khaoz_platform_window* window, [NativeTypeName("uint32_t *")] uint* display_ids, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required, khaoz_platform_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_window_display(khaoz_platform_window* window, [NativeTypeName("uint32_t")] uint display_id, [NativeTypeName("char *")] sbyte* name, [NativeTypeName("uint32_t")] uint capacity, khaoz_platform_display* display);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_platform_message_box_show([NativeTypeName("const char *")] sbyte* title, [NativeTypeName("const char *")] sbyte* text, khaoz_platform_result* result);

    [NativeTypeName("#define KHAOZ_PLATFORM_RECORD_VERSION 1u")]
    public const uint KHAOZ_PLATFORM_RECORD_VERSION = 1U;
}
