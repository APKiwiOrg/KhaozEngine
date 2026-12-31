#include "nav_world_calls.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdlib>
#include <future>
#include <utility>

#if defined(_WIN32)
#include <windows.h>
#else
#include <dlfcn.h>
#endif

using nav_test::left_behind;

namespace {

#if defined(__APPLE__)
// dyld never unloads an image that has thread-local variables.
constexpr bool leaves_memory = false;
constexpr const char* unload_case = "navigation can close its library, which macOS then keeps loaded";
#else
constexpr bool leaves_memory = true;
constexpr const char* unload_case = "navigation leaves memory with its library, whatever the caller still held";
#endif

/// The shared library that the build made beside this program.
class navigation_library {
  public:
    navigation_library() {
#if defined(_WIN32)
        const wchar_t* const variable = L"KHAOZ_NAV_TEST_LIBRARY";
        const auto size = GetEnvironmentVariableW(variable, nullptr, 0);
        REQUIRE(size > 1);
        location_.resize(size);
        REQUIRE(GetEnvironmentVariableW(variable, location_.data(), size) == size - 1);
        location_.pop_back();
        // GetModuleHandle asks for backslashes.
        std::ranges::replace(location_, L'/', L'\\');
        handle_ = LoadLibraryW(location_.c_str());
#else
        const auto* location = std::getenv("KHAOZ_NAV_TEST_LIBRARY");
        REQUIRE(location != nullptr);
        location_ = location;
        handle_ = dlopen(location_.c_str(), RTLD_NOW | RTLD_LOCAL);
#endif
        REQUIRE(handle_ != nullptr);
    }
    navigation_library(const navigation_library&) = delete;
    navigation_library& operator=(const navigation_library&) = delete;
    ~navigation_library() { close(); }

    [[nodiscard]] nav_test::navigation_calls calls() const {
        nav_test::navigation_calls found;
        find(found.read_blocks, "khaoz_nav_square_read");
        find(found.release_blocks, "khaoz_nav_blocks_release");
        find(found.create_world, "khaoz_nav_world_create");
        find(found.change_world, "khaoz_nav_world_change");
        find(found.release_world, "khaoz_nav_world_release");
        find(found.create_search, "khaoz_nav_search_create");
        find(found.release_search, "khaoz_nav_search_release");
        find(found.find_path, "khaoz_nav_world_path");
        find(found.release_route, "khaoz_nav_route_release");
        find(found.hold_drop, "khaoz_nav_drop_hold");
        find(found.release_drop, "khaoz_nav_drop_release");
        find(found.create_budget, "khaoz_nav_world_budget_create");
        find(found.counts, "khaoz_nav_world_budget_counts");
        find(found.drain, "khaoz_nav_world_budget_drain");
        find(found.release_budget, "khaoz_nav_world_budget_release");
        return found;
    }
    bool close() noexcept {
        const auto handle = std::exchange(handle_, nullptr);
#if defined(_WIN32)
        return !handle || FreeLibrary(handle) != 0;
#else
        return !handle || dlclose(handle) == 0;
#endif
    }
    void leave_open() noexcept { handle_ = nullptr; }
    /// Whether the system still has it in memory, by its own account.
    [[nodiscard]] bool in_memory() const noexcept {
#if defined(_WIN32)
        return GetModuleHandleW(location_.c_str()) != nullptr;
#else
        void* const again = dlopen(location_.c_str(), RTLD_NOW | RTLD_NOLOAD);
        return again && dlclose(again) == 0;
#endif
    }

  private:
    template <class Function> void find(Function& function, const char* name) const {
#if defined(_WIN32)
        const auto address = GetProcAddress(handle_, name);
        REQUIRE(address != nullptr);
        // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast): GetProcAddress returns FARPROC for the named C export.
        function = std::bit_cast<Function>(address);
#else
        const auto address = dlsym(handle_, name);
        REQUIRE(address != nullptr);
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): POSIX allows recovering the function type.
        function = reinterpret_cast<Function>(address);
#endif
    }

#if defined(_WIN32)
    std::wstring location_;
    HMODULE handle_{};
#else
    std::string location_;
    void* handle_{};
#endif
};

} // namespace

TEST_SUITE("nav_world_unload") {
    TEST_CASE(unload_case) {
        // What stays in the shared budget comes last, because macOS keeps it for the next round.
        for (const bool own_budget : {true, false})
            for (const auto leaves : {left_behind::nothing, left_behind::waiting_storage, left_behind::holds}) {
                CAPTURE(own_budget);
                CAPTURE(static_cast<int>(leaves));
                navigation_library library;
                CHECK(library.in_memory());
                // glibc keeps a library as long as a thread that used it can still run one of its destructors.
                std::async(std::launch::async, [&] {
                    nav_test::use_navigation(library.calls(), own_budget, leaves);
                }).get();
                CHECK(library.close());
                CHECK(library.in_memory() != leaves_memory);
            }
    }
}

TEST_SUITE("nav_world_end") {
    TEST_CASE("the process ends while the linked navigation and that of a library still hold everything") {
        navigation_library library;
        for (const auto& calls : {nav_test::navigation_calls{}, library.calls()})
            for (const bool own_budget : {true, false})
                nav_test::use_navigation(calls, own_budget, left_behind::holds);
        library.leave_open();
    }
}
