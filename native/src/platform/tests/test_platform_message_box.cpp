#include "platform/platform_state.hpp"
#include "platform_replay.hpp"

#include <mutex>
#include <string>
#include <thread>

extern "C" int KHAOZ_CALL ke_platform_fixture_message_box(int(KHAOZ_CALL* stand_in)(uint32_t flags, const char* title,
                                                                                    const char* text));

namespace {
using khaoz::platform::test::select_driver;
using khaoz::platform::test::Window;

struct ShownBox {
    int count{};
    int answer{1};
    uint32_t flags{};
    std::string title;
    std::string text;
    uint32_t nested_reason{};
    bool runtime_free{};
};

ShownBox shown;

int KHAOZ_CALL record(uint32_t flags, const char* title, const char* text) {
    ++shown.count;
    shown.flags = flags;
    shown.title = title;
    shown.text = text;
    khaoz_platform_result nested{};
    khaoz_platform_pump(&nested);
    shown.nested_reason = nested.reason;
    std::thread([] {
        const std::unique_lock lock(khaoz::platform::runtime().mutex, std::try_to_lock);
        shown.runtime_free = lock.owns_lock();
    }).join();
    return shown.answer;
}
} // namespace

TEST_SUITE_BEGIN("platform");

TEST_CASE("MessageBoxAbiWithoutDesktop") {
    // Without this driver hint the call would open a real box on the machine that runs the tests.
    select_driver();
    khaoz_platform_result result{};
    CHECK(khaoz_platform_message_box_show("title", "text", &result) == KHAOZ_ERROR_FAULTED);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_OPERATION_FAILED);
    CHECK(SDL_WasInit(0) == 0);
    SDL_Quit();
}

TEST_CASE("MessageBoxAbiCarriesItsText") {
    select_driver();
    Window window;
    window.create("message box");
    shown = {};
    REQUIRE(ke_platform_fixture_message_box(record) == 1);

    khaoz_platform_result result{};
    constexpr char title[] = "Spiel \xc3\xa4";
    constexpr char text[] = "Treiber zu alt.\n\n/tmp/\xe6\x97\xa5.log";
    REQUIRE(khaoz_platform_message_box_show(title, text, &result) == KHAOZ_OK);
    CHECK(shown.count == 1);
    CHECK(shown.flags == SDL_MESSAGEBOX_ERROR);
    CHECK(shown.title == title);
    CHECK(shown.text == text);
    CHECK(shown.nested_reason == KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS);
    CHECK(shown.runtime_free);

    CHECK(khaoz_platform_message_box_show(nullptr, text, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_platform_message_box_show(title, nullptr, &result) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_platform_message_box_show(title, text, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
    std::thread([&] {
        khaoz_platform_result other{};
        CHECK(khaoz_platform_message_box_show(title, text, &other) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(other.reason == KHAOZ_PLATFORM_REASON_WRONG_OWNER);
    }).join();
    CHECK(shown.count == 1);

    shown.answer = 0;
    CHECK(khaoz_platform_message_box_show(title, text, &result) == KHAOZ_ERROR_FAULTED);
    CHECK(result.reason == KHAOZ_PLATFORM_REASON_OPERATION_FAILED);
    CHECK(shown.count == 2);
}

TEST_SUITE_END();
