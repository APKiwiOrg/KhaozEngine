#include "platform_icons.hpp"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <bit>
#include <memory>
#include <utility>
#include <vector>

namespace khaoz::platform {
namespace {

struct DeleteBitmap {
    void operator()(HBITMAP bitmap) const { DeleteObject(bitmap); }
};

struct DeleteIcon {
    void operator()(HICON icon) const { DestroyIcon(icon); }
};

using Bitmap = std::unique_ptr<std::remove_pointer_t<HBITMAP>, DeleteBitmap>;
using Icon = std::unique_ptr<std::remove_pointer_t<HICON>, DeleteIcon>;

HWND handle(SDL_Window* window) {
    return static_cast<HWND>(
        SDL_GetPointerProperty(SDL_GetWindowProperties(window), SDL_PROP_WINDOW_WIN32_HWND_POINTER, nullptr));
}

Icon make_icon(const khaoz_platform_icon_image& image) {
    BITMAPINFO bitmap{};
    bitmap.bmiHeader.biSize = sizeof(bitmap.bmiHeader);
    bitmap.bmiHeader.biWidth = image.width;
    bitmap.bmiHeader.biHeight = -image.height;
    bitmap.bmiHeader.biPlanes = 1;
    bitmap.bmiHeader.biBitCount = 32;
    bitmap.bmiHeader.biCompression = BI_RGB;

    void* target = nullptr;
    const Bitmap color(CreateDIBSection(nullptr, &bitmap, DIB_RGB_COLORS, &target, nullptr, 0));
    if (color == nullptr)
        return {};

    const auto width = static_cast<size_t>(image.width);
    const auto height = static_cast<size_t>(image.height);
    const auto mask_pitch = ((width + 15) / 16) * 2;
    std::vector<uint8_t> mask_pixels(mask_pitch * height);
    auto pixels = std::span(static_cast<uint8_t*>(target), image.byte_count);
    const auto rgba = std::span(image.rgba, image.byte_count);
    for (size_t i = 0; i < pixels.size(); i += 4) {
        pixels[i] = rgba[i + 2];
        pixels[i + 1] = rgba[i + 1];
        pixels[i + 2] = rgba[i];
        pixels[i + 3] = rgba[i + 3];
        if (rgba[i + 3] == 0) {
            const size_t pixel = i / 4;
            const size_t x = pixel % width;
            mask_pixels[(pixel / width) * mask_pitch + x / 8] |= static_cast<uint8_t>(0x80u >> (x % 8));
        }
    }
    const Bitmap mask(CreateBitmap(image.width, image.height, 1, 1, mask_pixels.data()));
    if (mask == nullptr)
        return {};

    ICONINFO info{};
    info.fIcon = TRUE;
    info.hbmMask = mask.get();
    info.hbmColor = color.get();
    return Icon(CreateIconIndirect(&info));
}

bool set_class_icon(HWND hwnd, int index, ULONG_PTR value, ULONG_PTR& previous) {
    SetLastError(ERROR_SUCCESS);
    previous = SetClassLongPtrW(hwnd, index, static_cast<LONG_PTR>(value));
    return previous != 0 || GetLastError() == ERROR_SUCCESS;
}

// The class is shared by SDL windows. Independent copies keep its icons valid if the source window closes.
struct ClassIcons {
    Icon large;
    Icon small;
    ULONG_PTR original_large{};
    ULONG_PTR original_small{};

    bool apply(HWND hwnd, HICON window_large, HICON window_small) {
        Icon next_large(CopyIcon(window_large));
        Icon next_small(CopyIcon(window_small));
        ULONG_PTR previous_large = 0;
        ULONG_PTR previous_small = 0;
        if (next_large == nullptr || next_small == nullptr ||
            !set_class_icon(hwnd, GCLP_HICON, std::bit_cast<ULONG_PTR>(next_large.get()), previous_large))
            return false;
        if (!set_class_icon(hwnd, GCLP_HICONSM, std::bit_cast<ULONG_PTR>(next_small.get()), previous_small)) {
            if (!set_class_icon(hwnd, GCLP_HICON, previous_large, previous_small)) {
                if (large == nullptr)
                    original_large = previous_large;
                large = std::move(next_large);
            }
            return false;
        }
        if (large == nullptr)
            original_large = previous_large;
        if (small == nullptr)
            original_small = previous_small;
        large = std::move(next_large);
        small = std::move(next_small);
        return true;
    }

    void restore(HWND hwnd) const {
        ULONG_PTR unused = 0;
        if (large != nullptr && GetClassLongPtrW(hwnd, GCLP_HICON) == std::bit_cast<ULONG_PTR>(large.get()))
            set_class_icon(hwnd, GCLP_HICON, original_large, unused);
        if (small != nullptr && GetClassLongPtrW(hwnd, GCLP_HICONSM) == std::bit_cast<ULONG_PTR>(small.get()))
            set_class_icon(hwnd, GCLP_HICONSM, original_small, unused);
    }
};

ClassIcons class_icons;

} // namespace

bool WindowIcons::apply(SDL_Window* window, std::span<const khaoz_platform_icon_image> images) {
    const HWND hwnd = handle(window);
    if (hwnd == nullptr)
        return true;
    const UINT dpi = GetDpiForWindow(hwnd);
    auto large =
        make_icon(closest_icon(images, GetSystemMetricsForDpi(SM_CXICON, dpi), GetSystemMetricsForDpi(SM_CYICON, dpi)));
    auto small = make_icon(
        closest_icon(images, GetSystemMetricsForDpi(SM_CXSMICON, dpi), GetSystemMetricsForDpi(SM_CYSMICON, dpi)));
    if (large == nullptr || small == nullptr || !class_icons.apply(hwnd, large.get(), small.get()))
        return SDL_SetError("Could not install Win32 window and class icons");

    SendMessageW(hwnd, WM_SETICON, ICON_BIG, std::bit_cast<LPARAM>(large.get()));
    SendMessageW(hwnd, WM_SETICON, ICON_SMALL, std::bit_cast<LPARAM>(small.get()));
    const Icon old_large(static_cast<HICON>(std::exchange(large_, large.release())));
    const Icon old_small(static_cast<HICON>(std::exchange(small_, small.release())));
    return true;
}

void WindowIcons::detach(SDL_Window* window) {
    const HWND hwnd = handle(window);
    if (large_ != nullptr) {
        SendMessageW(hwnd, WM_SETICON, ICON_BIG, 0);
        SendMessageW(hwnd, WM_SETICON, ICON_SMALL, 0);
        const Icon old_large(static_cast<HICON>(std::exchange(large_, nullptr)));
        const Icon old_small(static_cast<HICON>(std::exchange(small_, nullptr)));
    }
}

void WindowIcons::restore_class_icon(SDL_Window* window) {
    if (const HWND hwnd = handle(window); hwnd != nullptr)
        class_icons.restore(hwnd);
}

void WindowIcons::release_class_icon() { class_icons = {}; }

} // namespace khaoz::platform
