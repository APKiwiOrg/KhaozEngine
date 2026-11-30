#include "platform_replay.hpp"

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <algorithm>
#include <bit>
#include <cstddef>
#include <future>
#include <ostream>
#include <semaphore>
#include <span>
#include <stop_token>
#include <string_view>
#include <thread>
#include <vector>

namespace {
using khaoz::platform::test::select_driver;
using khaoz::platform::test::Window;
using Rgba = std::array<uint8_t, 4>;

void require_hosted_windows() {
    const char* driver = SDL_getenv("KE_NATIVE_DESKTOP_TEST_DRIVER");
    REQUIRE(driver != nullptr);
    REQUIRE(std::string_view(driver) == "windows");
    select_driver("windows");
}

HWND hwnd_for(const Window& window) {
    khaoz_platform_native_handles handles{};
    REQUIRE(khaoz_platform_window_native_handles(window.handle, &handles) == KHAOZ_OK);
    REQUIRE(handles.kind == KHAOZ_PLATFORM_WINDOW_KIND_WIN32);
    REQUIRE(handles.window != nullptr);
    return static_cast<HWND>(handles.window);
}

struct IconImage {
    int32_t width;
    int32_t height;
    std::vector<uint8_t> pixels;

    IconImage(SIZE size, uint8_t marker) : width(static_cast<int32_t>(size.cx)), height(static_cast<int32_t>(size.cy)) {
        REQUIRE(width >= 4);
        REQUIRE(height >= 4);
        const auto columns = static_cast<size_t>(width);
        const auto rows = static_cast<size_t>(height);
        const std::array<Rgba, 4> palette{
            Rgba{marker, 53, 211, 255},
            Rgba{91, marker, 7, 255},
            Rgba{39, 121, marker, 255},
            Rgba{227, 63, marker, 255},
        };
        pixels.resize(columns * rows * 4);
        for (size_t y = 0; y < rows; ++y) {
            for (size_t x = 0; x < columns; ++x) {
                const size_t pair = y < rows / 2 ? 0 : 2;
                auto rgba = std::span(pixels).subspan((y * columns + x) * 4, 4);
                std::ranges::copy(palette.at(pair + (x < columns / 2 ? 0 : 1)), rgba.begin());
            }
        }
        pixels.at(4 + 3) = 0;
        pixels.at(pixels.size() - 3 * 4 + 3) = 0;
        pixels.at((columns + 2) * 4 + 3) = 128;
    }

    khaoz_platform_icon_image image() const {
        return {pixels.data(), width, height, static_cast<uint32_t>(pixels.size())};
    }
};

struct IconBitmaps {
    ICONINFO info{};
    ~IconBitmaps() {
        if (info.hbmColor != nullptr)
            DeleteObject(info.hbmColor);
        if (info.hbmMask != nullptr)
            DeleteObject(info.hbmMask);
    }
};

struct ScreenDc {
    HDC handle = GetDC(nullptr);
    ~ScreenDc() {
        if (handle != nullptr)
            ReleaseDC(nullptr, handle);
    }
};

BITMAPINFOHEADER readback_header(const IconImage& expected, WORD bits) {
    BITMAPINFOHEADER header{};
    header.biSize = static_cast<DWORD>(sizeof(header));
    header.biWidth = expected.width;
    header.biHeight = -expected.height;
    header.biPlanes = 1;
    header.biBitCount = bits;
    header.biCompression = BI_RGB;
    return header;
}

void require_bitmap_extent(HBITMAP bitmap, const IconImage& expected) {
    BITMAP extent{};
    REQUIRE(GetObjectW(bitmap, static_cast<int>(sizeof(extent)), &extent) == static_cast<int>(sizeof(extent)));
    REQUIRE(extent.bmWidth == expected.width);
    REQUIRE(extent.bmHeight == expected.height);
}

void check_icon(ULONG_PTR handle, const IconImage& expected) {
    IconBitmaps bitmaps;
    REQUIRE(GetIconInfo(std::bit_cast<HICON>(handle), &bitmaps.info) != 0);
    require_bitmap_extent(bitmaps.info.hbmColor, expected);
    require_bitmap_extent(bitmaps.info.hbmMask, expected);
    const ScreenDc dc;
    REQUIRE(dc.handle != nullptr);
    const auto rows = static_cast<UINT>(expected.height);
    const auto columns = static_cast<size_t>(expected.width);

    std::vector<uint8_t> bgra(expected.pixels.size());
    BITMAPINFO color_info{};
    color_info.bmiHeader = readback_header(expected, 32);
    REQUIRE(GetDIBits(dc.handle, bitmaps.info.hbmColor, 0, rows, bgra.data(), &color_info, DIB_RGB_COLORS) ==
            expected.height);

    struct MaskDib {
        BITMAPINFO info;
        RGBQUAD white;
    };
    static_assert(offsetof(MaskDib, white) == sizeof(BITMAPINFOHEADER) + sizeof(RGBQUAD));
    MaskDib mask_info{};
    mask_info.info.bmiHeader = readback_header(expected, 1);
    mask_info.white = RGBQUAD{255, 255, 255, 0};
    const size_t mask_stride = ((columns + 31) / 32) * 4;
    std::vector<uint8_t> mask(mask_stride * static_cast<size_t>(rows));
    REQUIRE(GetDIBits(dc.handle, bitmaps.info.hbmMask, 0, rows, mask.data(), &mask_info.info, DIB_RGB_COLORS) ==
            expected.height);

    for (size_t y = 0; y < static_cast<size_t>(rows); ++y) {
        for (size_t x = 0; x < columns; ++x) {
            CAPTURE(x);
            CAPTURE(y);
            const size_t offset = (y * columns + x) * 4;
            const auto rgba = std::span(expected.pixels).subspan(offset, 4);
            const auto pixel = std::span(bgra).subspan(offset, 4);
            if (rgba[3] == 255) {
                CHECK(pixel[0] == rgba[2]);
                CHECK(pixel[1] == rgba[1]);
                CHECK(pixel[2] == rgba[0]);
            }
            const auto bits = static_cast<uint32_t>(mask.at(y * mask_stride + x / 8));
            CHECK(((bits & (0x80u >> (x % 8))) != 0) == (rgba[3] == 0));
        }
    }
}
} // namespace

TEST_SUITE("platform") {
    TEST_CASE("WindowAbiWin32IconPair") {
        require_hosted_windows();
        Window source;
        Window survivor;
        source.create("window icon");
        survivor.create("icon survivor");
        const HWND hwnd = hwnd_for(source);
        const UINT dpi = GetDpiForWindow(hwnd);
        const IconImage large({GetSystemMetricsForDpi(SM_CXICON, dpi), GetSystemMetricsForDpi(SM_CYICON, dpi)}, 173);
        const IconImage small({GetSystemMetricsForDpi(SM_CXSMICON, dpi), GetSystemMetricsForDpi(SM_CYSMICON, dpi)},
                              109);
        const std::array images{small.image(), large.image()};
        const khaoz_platform_icon_set set{sizeof(set), KHAOZ_PLATFORM_RECORD_VERSION, images.data(),
                                          static_cast<uint32_t>(images.size())};
        khaoz_platform_result result{};
        const auto status = khaoz_platform_window_set_icon(source.handle, &set, &result);
        if (status != KHAOZ_OK) {
            std::array<char, 256> diagnostic{};
            khaoz_last_error_message(diagnostic.data(), static_cast<uint32_t>(diagnostic.size()));
            FAIL("Win32 icon refusal " << result.reason << ": " << diagnostic.data());
        }

        check_icon(static_cast<ULONG_PTR>(SendMessageW(hwnd, WM_GETICON, ICON_BIG, 0)), large);
        check_icon(static_cast<ULONG_PTR>(SendMessageW(hwnd, WM_GETICON, ICON_SMALL, 0)), small);

        REQUIRE(khaoz_platform_window_destroy(source.handle, &result) == KHAOZ_OK);
        source.handle = nullptr;
        const HWND remaining = hwnd_for(survivor);
        check_icon(GetClassLongPtrW(remaining, GCLP_HICON), large);
        check_icon(GetClassLongPtrW(remaining, GCLP_HICONSM), small);
    }

    TEST_CASE("WindowAbiWin32ClipboardContention") {
        require_hosted_windows();
        Window window;
        window.create("clipboard contention");
        khaoz_platform_result result{};
        std::array<char, 32> text{};
        uint32_t required = 0;
        REQUIRE(khaoz_platform_window_clipboard_write(window.handle, "", &result) == KHAOZ_OK);
        REQUIRE(khaoz_platform_window_clipboard_read(window.handle, text.data(), static_cast<uint32_t>(text.size()),
                                                     &required, &result) == KHAOZ_OK);
        CHECK(required == 1);
        CHECK(text.front() == '\0');

        constexpr char sample[] = "clipboard lock control";
        REQUIRE(khaoz_platform_window_clipboard_write(window.handle, sample, &result) == KHAOZ_OK);
        REQUIRE(khaoz_platform_window_clipboard_read(window.handle, text.data(), static_cast<uint32_t>(text.size()),
                                                     &required, &result) == KHAOZ_OK);
        CHECK(std::string_view(text.data()) == sample);

        std::promise<bool> opened;
        auto ready = opened.get_future();
        std::binary_semaphore release{0};
        const std::jthread holder([&](std::stop_token stop) {
            const bool held = OpenClipboard(nullptr) != 0;
            opened.set_value(held);
            if (!held)
                return;
            const std::stop_callback release_clipboard(stop, [&] { release.release(); });
            release.acquire();
            CloseClipboard();
        });
        REQUIRE(ready.get());
        text.fill('!');
        CHECK(khaoz_platform_window_clipboard_read(window.handle, text.data(), static_cast<uint32_t>(text.size()),
                                                   &required, &result) == KHAOZ_ERROR_FAULTED);
        CHECK(result.reason == KHAOZ_PLATFORM_REASON_OPERATION_FAILED);
        CHECK(required == 0);
        CHECK(text.front() == '!');
    }
}
