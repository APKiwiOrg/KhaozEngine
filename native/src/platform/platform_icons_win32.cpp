#include "platform_icons.hpp"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <algorithm>
#include <bit>
#include <cstddef>
#include <memory>
#include <utility>
#include <vector>

namespace khaoz::platform {
namespace {

struct DeleteIcon {
    void operator()(HICON icon) const { DestroyIcon(icon); }
};

using Icon = std::unique_ptr<std::remove_pointer_t<HICON>, DeleteIcon>;

HWND handle(SDL_Window* window) {
    return static_cast<HWND>(
        SDL_GetPointerProperty(SDL_GetWindowProperties(window), SDL_PROP_WINDOW_WIN32_HWND_POINTER, nullptr));
}

struct IconPair {
    Icon window;
    Icon window_class;
    DWORD error{};
};

IconPair make_icons(const khaoz_platform_icon_image& image) {
    BITMAPINFOHEADER header{};
    header.biSize = static_cast<DWORD>(sizeof(header));
    header.biWidth = image.width;
    header.biHeight = 2 * image.height;
    header.biPlanes = 1;
    header.biBitCount = 32;
    header.biCompression = BI_RGB;
    header.biSizeImage = image.byte_count;

    const auto width = static_cast<size_t>(image.width);
    const auto height = static_cast<size_t>(image.height);
    const size_t mask_stride = ((width + 31) / 32) * 4;
    const size_t size = sizeof(header) + image.byte_count + mask_stride * height;
    // The resource takes a DWORD-aligned header, bottom-up BGRA pixels and a padded one-bit mask.
    std::vector<DWORD> resource(size / sizeof(DWORD));
    auto bytes = std::as_writable_bytes(std::span(resource));
    std::ranges::copy(std::as_bytes(std::span(&header, 1)), bytes.begin());
    auto pixels = bytes.subspan(sizeof(header), image.byte_count);
    auto mask = bytes.subspan(sizeof(header) + image.byte_count);
    const auto rgba = std::span(image.rgba, image.byte_count);
    for (size_t row = 0; row < height; ++row) {
        for (size_t column = 0; column < width; ++column) {
            const size_t src = ((height - row - 1) * width + column) * 4;
            const size_t dst = (row * width + column) * 4;
            pixels[dst] = static_cast<std::byte>(rgba[src + 2]);
            pixels[dst + 1] = static_cast<std::byte>(rgba[src + 1]);
            pixels[dst + 2] = static_cast<std::byte>(rgba[src]);
            pixels[dst + 3] = static_cast<std::byte>(rgba[src + 3]);
            if (rgba[src + 3] == 0)
                mask[row * mask_stride + column / 8] |= static_cast<std::byte>(0x80u >> (column % 8));
        }
    }

    const auto create = [&] {
        return Icon(CreateIconFromResourceEx(std::bit_cast<PBYTE>(resource.data()), static_cast<DWORD>(size), TRUE,
                                             0x00030000, image.width, image.height, LR_DEFAULTCOLOR));
    };
    Icon window = create();
    if (window == nullptr)
        return {{}, {}, GetLastError()};
    Icon window_class = create();
    const DWORD error = window_class == nullptr ? GetLastError() : ERROR_SUCCESS;
    return {std::move(window), std::move(window_class), error};
}

struct ClassIconUpdate {
    ULONG_PTR previous;
    DWORD error;
    bool applied;
};

ClassIconUpdate set_class_icon(HWND hwnd, int index, ULONG_PTR value) {
    SetLastError(ERROR_SUCCESS);
    const auto previous = SetClassLongPtrW(hwnd, index, static_cast<LONG_PTR>(value));
    const auto error = GetLastError();
    // An empty previous class slot also returns zero. Check the installed value directly.
    return {previous, error, GetClassLongPtrW(hwnd, index) == value};
}

// The class is shared by SDL windows. Independent copies keep its icons valid if the source window closes.
struct ClassIcons {
    Icon large;
    Icon small;
    ULONG_PTR original_large{};
    ULONG_PTR original_small{};

    bool apply(HWND hwnd, Icon next_large, Icon next_small) {
        const auto big = set_class_icon(hwnd, GCLP_HICON, std::bit_cast<ULONG_PTR>(next_large.get()));
        if (!big.applied)
            return SDL_SetError("SetClassLongPtrW failed for the large icon (Win32 error %lu)", big.error);

        const auto little = set_class_icon(hwnd, GCLP_HICONSM, std::bit_cast<ULONG_PTR>(next_small.get()));
        if (!little.applied) {
            if (!set_class_icon(hwnd, GCLP_HICON, big.previous).applied) {
                if (large == nullptr)
                    original_large = big.previous;
                large = std::move(next_large);
            }
            return SDL_SetError("SetClassLongPtrW failed for the small icon (Win32 error %lu)", little.error);
        }
        if (large == nullptr)
            original_large = big.previous;
        if (small == nullptr)
            original_small = little.previous;
        large = std::move(next_large);
        small = std::move(next_small);
        return true;
    }

    void restore(HWND hwnd) const {
        if (large != nullptr && GetClassLongPtrW(hwnd, GCLP_HICON) == std::bit_cast<ULONG_PTR>(large.get()))
            set_class_icon(hwnd, GCLP_HICON, original_large);
        if (small != nullptr && GetClassLongPtrW(hwnd, GCLP_HICONSM) == std::bit_cast<ULONG_PTR>(small.get()))
            set_class_icon(hwnd, GCLP_HICONSM, original_small);
    }
};

ClassIcons class_icons;

} // namespace

bool WindowIcons::apply(SDL_Window* window, std::span<const khaoz_platform_icon_image> images) {
    const HWND hwnd = handle(window);
    if (hwnd == nullptr)
        return true;
    const UINT dpi = GetDpiForWindow(hwnd);
    auto large = make_icons(
        closest_icon(images, GetSystemMetricsForDpi(SM_CXICON, dpi), GetSystemMetricsForDpi(SM_CYICON, dpi)));
    if (large.window_class == nullptr)
        return SDL_SetError("CreateIconFromResourceEx failed for the large icon (Win32 error %lu)", large.error);
    auto small = make_icons(
        closest_icon(images, GetSystemMetricsForDpi(SM_CXSMICON, dpi), GetSystemMetricsForDpi(SM_CYSMICON, dpi)));
    if (small.window_class == nullptr)
        return SDL_SetError("CreateIconFromResourceEx failed for the small icon (Win32 error %lu)", small.error);
    if (!class_icons.apply(hwnd, std::move(large.window_class), std::move(small.window_class)))
        return false;

    SendMessageW(hwnd, WM_SETICON, ICON_BIG, std::bit_cast<LPARAM>(large.window.get()));
    SendMessageW(hwnd, WM_SETICON, ICON_SMALL, std::bit_cast<LPARAM>(small.window.get()));
    const Icon old_large(static_cast<HICON>(std::exchange(large_, large.window.release())));
    const Icon old_small(static_cast<HICON>(std::exchange(small_, small.window.release())));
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
