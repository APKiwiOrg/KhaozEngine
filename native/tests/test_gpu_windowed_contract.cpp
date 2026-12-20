#include "gpu/dispatch.hpp"
#include "gpu/presentation/foreign_vulkan_window.hpp"
#include "gpu/presentation/windowed_api.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstring>
#include <ostream>
#include <string_view>

namespace {
using namespace khaoz::gpu;

khaoz_gpu_device_windowed_desc request_for(khaoz_gpu_window_kind kind = KHAOZ_GPU_WINDOW_XLIB) {
    khaoz_gpu_device_windowed_desc request{};
    request.size = sizeof(request);
    request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.width = 640;
    request.height = 480;
    request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE;
    request.window = {sizeof(request.window),
                      KHAOZ_GPU_DESCRIPTOR_VERSION,
                      static_cast<uint32_t>(kind),
                      0,
                      1,
                      kind == KHAOZ_GPU_WINDOW_COCOA || kind == KHAOZ_GPU_WINDOW_PLATFORM ? uint64_t{0} : uint64_t{2}};
    request.startup.size = sizeof(request.startup);
    request.startup.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    request.startup.legacy.size = sizeof(request.startup.legacy);
    request.startup.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return request;
}

khaoz_gpu_handle accept(const khaoz_gpu_device_windowed_desc& request, device_open_options options,
                        std::unique_ptr<window_lease> lease) {
    CHECK(lease->host().window == request.window.window);
    CHECK(lease->host().display_or_module == request.window.display_or_module);
    CHECK(lease->host().kind == request.window.kind);
    CHECK(lease->drawable().width == request.width);
    CHECK(lease->drawable().height == request.height);
    CHECK(lease->drawable().available == ((request.flags & KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE) != 0));
    CHECK(options.frames_in_flight == (request.startup.frames_in_flight == 0 ? 3u : request.startup.frames_in_flight));
    return lease->host().window;
}

template <class Change>
void reject(khaoz_gpu_device_windowed_desc request, Change change, khaoz_gpu_reason reason, uint32_t kind = 0) {
    khaoz_gpu_handle device{};
    khaoz_gpu_refusal refusal{};
    REQUIRE(create_windowed_device(&request, &device, &refusal, accept) == KHAOZ_OK);
    CHECK(device == request.window.window);
    change(request);
    CHECK(create_windowed_device(&request, &device, &refusal, accept) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == reason);
    CHECK(refusal.actual_kind == kind);
    CHECK(device == 0);
}

struct test_host {
    enum class state : uint8_t { available, held, instance_destroyed, released };
    state lifetime{state::available};
    drawable_pixels drawable{320, 200, false, 4};
    enum class surface_failure : uint8_t { none, provide_error, throw_after_creation };
    bool retain_fails{};
    surface_failure fail_surface{};
    bool surface_live{};
    const VkAllocationCallbacks* allocator{};
};

test_host& fixture(const window_host& host) { return *static_cast<test_host*>(host.context); }

constexpr auto instance = [] { return std::bit_cast<VkInstance>(uintptr_t{1}); };
constexpr auto surface = [] { return std::bit_cast<VkSurfaceKHR>(uint64_t{2}); };

VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL loader(VkInstance, const char*) { return nullptr; }

window_host retained_host(test_host& state, khaoz_gpu_window_kind kind = KHAOZ_GPU_WINDOW_XLIB) {
    auto host = borrowed_window_host(request_for(kind).window, state.drawable);
    host.context = &state;
    host.retain = [](const window_host& value, window_acquisition& acquisition) {
        CHECK(fixture(value).lifetime == test_host::state::available);
        auto& retained = fixture(value);
        retained.lifetime = test_host::state::held;
        acquisition.acquired();
        if (retained.retain_fails)
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER, "Retain failed after acquisition");
    };
    host.release = [](const window_host& value) noexcept {
        CHECK(fixture(value).lifetime != test_host::state::released);
        CHECK_FALSE(fixture(value).surface_live);
        fixture(value).lifetime = test_host::state::released;
    };
    host.drawable = [](const window_host& value) { return fixture(value).drawable; };
    host.vulkan.create = [](const window_host& value, PFN_vkGetInstanceProcAddr get, VkInstance object,
                            const VkAllocationCallbacks* allocator, VkSurfaceKHR* output) {
        CHECK(get == loader);
        CHECK(object == instance());
        CHECK(fixture(value).lifetime == test_host::state::held);
        fixture(value).allocator = allocator;
        fixture(value).surface_live = true;
        *output = surface();
        switch (fixture(value).fail_surface) {
        case test_host::surface_failure::provide_error:
            return surface_creation_result{VK_ERROR_SURFACE_LOST_KHR, "vkCreateXlibSurfaceKHR"};
        case test_host::surface_failure::throw_after_creation:
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER, "The provider failed after creating a surface");
        case test_host::surface_failure::none:
            return surface_creation_result{VK_SUCCESS, "vkCreateXlibSurfaceKHR"};
        }
        std::terminate();
    };
    host.vulkan.destroy = [](const window_host& value, PFN_vkGetInstanceProcAddr get, VkInstance object,
                             const VkAllocationCallbacks* allocator, VkSurfaceKHR child) noexcept {
        CHECK(get == loader);
        CHECK(object == instance());
        CHECK(child == surface());
        CHECK(allocator == fixture(value).allocator);
        CHECK(fixture(value).surface_live);
        CHECK(fixture(value).lifetime == test_host::state::held);
        fixture(value).surface_live = false;
    };
    return host;
}

struct foreign_surface_driver {
    static constexpr auto poison = [] { return std::bit_cast<VkSurfaceKHR>(uint64_t{99}); };
    bool fail{};
    VkSurfaceKHR destroyed{};

    static VKAPI_ATTR VkResult VKAPI_CALL create(VkInstance, const VkInstanceCreateInfo*,
                                                 const VkAllocationCallbacks* allocator, VkSurfaceKHR* out) {
        auto& fixture = *static_cast<foreign_surface_driver*>(allocator->pUserData);
        *out = fixture.fail ? poison() : surface();
        return fixture.fail ? VK_ERROR_SURFACE_LOST_KHR : VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy(VkInstance, VkSurfaceKHR child, const VkAllocationCallbacks* allocator) {
        static_cast<foreign_surface_driver*>(allocator->pUserData)->destroyed = child;
    }

    static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL load(VkInstance, const char* name) {
        // NOLINTBEGIN(bugprone-bitwise-pointer-cast) The fake Vulkan loader erases known command signatures.
        if (std::string_view(name) == "vkCreateXlibSurfaceKHR")
            return std::bit_cast<PFN_vkVoidFunction>(&create);
        if (std::string_view(name) == "vkDestroySurfaceKHR")
            return std::bit_cast<PFN_vkVoidFunction>(&destroy);
        // NOLINTEND(bugprone-bitwise-pointer-cast)
        return nullptr;
    }
};

struct instance_scope {
    test_host& host;

    ~instance_scope() {
        CHECK_FALSE(host.surface_live);
        CHECK(host.lifetime == test_host::state::held);
        host.lifetime = test_host::state::instance_destroyed;
    }
};

} // namespace

TEST_SUITE("GpuWindowedContract") {

    TEST_CASE("WindowedHeadersRejectSizeAndVersionSeparately") {
        using request = khaoz_gpu_device_windowed_desc;
        SUBCASE("outer size") {
            reject(request_for(), [](request& value) { --value.size; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("outer version") {
            reject(request_for(), [](request& value) { --value.version; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("window size") {
            reject(request_for(), [](request& value) { --value.window.size; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("window version") {
            reject(request_for(), [](request& value) { --value.window.version; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("startup size") {
            reject(request_for(), [](request& value) { --value.startup.size; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("startup version") {
            reject(request_for(), [](request& value) { --value.startup.version; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("legacy size") {
            reject(request_for(), [](request& value) { --value.startup.legacy.size; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
        SUBCASE("legacy version") {
            reject(request_for(), [](request& value) { --value.startup.legacy.version; }, KHAOZ_GPU_REASON_DESCRIPTOR);
        }
    }

    TEST_CASE("WindowedRejectsUnassignedFlagsAndReservedFields") {
        using request = khaoz_gpu_device_windowed_desc;
        SUBCASE("unknown flag") {
            reject(request_for(), [](request& value) { value.flags |= 8u; }, KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("outer reserved") {
            reject(request_for(), [](request& value) { value.reserved = 1; }, KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("window reserved") {
            reject(request_for(), [](request& value) { value.window.reserved = 1; }, KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("drawable without extent") {
            reject(request_for(), [](request& value) { value.width = 0; }, KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
    }

    TEST_CASE("WindowedRejectsUnknownKindAndIncorrectHandlePairs") {
        using request = khaoz_gpu_device_windowed_desc;
        SUBCASE("kind") {
            reject(request_for(), [](request& value) { value.window.kind = 0; }, KHAOZ_GPU_REASON_WINDOW_KIND);
        }
        SUBCASE("window") {
            reject(
                request_for(), [](request& value) { value.window.window = 0; }, KHAOZ_GPU_REASON_WINDOW_HANDLES,
                KHAOZ_GPU_WINDOW_XLIB);
        }
        SUBCASE("Xlib display") {
            reject(
                request_for(), [](request& value) { value.window.display_or_module = 0; },
                KHAOZ_GPU_REASON_WINDOW_HANDLES, KHAOZ_GPU_WINDOW_XLIB);
        }
        SUBCASE("XID outside protocol range") {
            reject(
                request_for(), [](request& value) { value.window.window = uint64_t{1} << 32u; },
                KHAOZ_GPU_REASON_WINDOW_HANDLES, KHAOZ_GPU_WINDOW_XLIB);
        }
        SUBCASE("Win32 module") {
            reject(
                request_for(KHAOZ_GPU_WINDOW_WIN32), [](request& value) { value.window.display_or_module = 0; },
                KHAOZ_GPU_REASON_WINDOW_HANDLES, KHAOZ_GPU_WINDOW_WIN32);
        }
        SUBCASE("Wayland display") {
            reject(
                request_for(KHAOZ_GPU_WINDOW_WAYLAND), [](request& value) { value.window.display_or_module = 0; },
                KHAOZ_GPU_REASON_WINDOW_HANDLES, KHAOZ_GPU_WINDOW_WAYLAND);
        }
        SUBCASE("Cocoa extra handle") {
            reject(
                request_for(KHAOZ_GPU_WINDOW_COCOA), [](request& value) { value.window.display_or_module = 2; },
                KHAOZ_GPU_REASON_WINDOW_HANDLES, KHAOZ_GPU_WINDOW_COCOA);
        }
    }

    TEST_CASE("WindowedReusesValidatedStartupOptions") {
        using request = khaoz_gpu_device_windowed_desc;
        SUBCASE("backend") {
            reject(request_for(), [](request& value) { value.startup.backend = 2; }, KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("validation") {
            reject(
                request_for(), [](request& value) { value.startup.legacy.validation = 5; },
                KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("diagnostics") {
            reject(
                request_for(), [](request& value) { value.startup.diagnostic_features = 4; },
                KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("frame depth") {
            reject(
                request_for(), [](request& value) { value.startup.frames_in_flight = 1; },
                KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        }
        SUBCASE("admission only") {
            auto request = request_for();
            request.flags |= KHAOZ_GPU_WINDOW_ADMISSION_ONLY;
            khaoz_gpu_handle token{};
            const auto admit = [](const khaoz_gpu_device_windowed_desc&, device_open_options options,
                                  std::unique_ptr<window_lease>) -> khaoz_gpu_handle {
                CHECK(options.window_admission_only);
                return 0;
            };
            CHECK(create_windowed_device(&request, &token, nullptr, admit) == KHAOZ_OK);
            CHECK(token == 0);
        }
        SUBCASE("hidden nonzero extent") {
            auto value = request_for();
            value.flags = KHAOZ_GPU_WINDOW_VSYNC;
            value.startup.frames_in_flight = 4;
            khaoz_gpu_handle token{};
            CHECK(create_windowed_device(&value, &token, nullptr, accept) == KHAOZ_OK);
            CHECK(token != 0);
        }
    }

    TEST_CASE("WindowedExportIdentifiesUnavailableRoutes") {
        const auto check_route = [](khaoz_gpu_window_kind kind, khaoz_gpu_backend backend, khaoz_gpu_reason expected) {
            auto request = request_for(kind);
            request.startup.backend = backend;
            khaoz_gpu_handle token = 1;
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_device_create_windowed(&request, &token, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(token == 0);
            CHECK(refusal.reason == expected);
            CHECK(refusal.actual_kind == kind);
            CHECK(refusal.invalid_value == backend);
            if (kind == KHAOZ_GPU_WINDOW_PLATFORM) {
                request.window.display_or_module = 2;
                CHECK(khaoz_gpu_device_create_windowed(&request, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_HANDLES);
            }
        };
        constexpr auto unavailable = KHAOZ_GPU_REASON_WINDOW_KIND_UNSUPPORTED;
        SUBCASE("Win32 on the Metal route") {
            check_route(KHAOZ_GPU_WINDOW_WIN32, KHAOZ_GPU_BACKEND_METAL, unavailable);
        }
#if !defined(_WIN32)
        SUBCASE("Win32 on another platform") {
            check_route(KHAOZ_GPU_WINDOW_WIN32, KHAOZ_GPU_BACKEND_VULKAN, unavailable);
        }
#else
        SUBCASE("invalid HWND") {
            auto request = request_for(KHAOZ_GPU_WINDOW_WIN32);
            khaoz_gpu_handle token = 1;
            khaoz_gpu_refusal refusal{};
            CHECK(khaoz_gpu_device_create_windowed(&request, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(token == 0);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_HANDLES);
            CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_WIN32);
        }
#endif
#if !defined(__linux__)
        SUBCASE("Xlib on another platform") {
            check_route(KHAOZ_GPU_WINDOW_XLIB, KHAOZ_GPU_BACKEND_VULKAN, unavailable);
        }
        SUBCASE("Wayland on another platform") {
            check_route(KHAOZ_GPU_WINDOW_WAYLAND, KHAOZ_GPU_BACKEND_VULKAN, unavailable);
        }
#endif
        SUBCASE("Cocoa Vulkan") {
            check_route(KHAOZ_GPU_WINDOW_COCOA, KHAOZ_GPU_BACKEND_VULKAN, KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE);
        }
#if !defined(__APPLE__)
        SUBCASE("Cocoa Metal on another platform") {
            check_route(KHAOZ_GPU_WINDOW_COCOA, KHAOZ_GPU_BACKEND_METAL, KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE);
        }
#endif
        SUBCASE("Platform") {
            check_route(KHAOZ_GPU_WINDOW_PLATFORM, KHAOZ_GPU_BACKEND_VULKAN,
                        KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE);
        }
    }

#if defined(__APPLE__)
    TEST_CASE("CocoaMetalAdmissionRequiresTheProcessMainThread") {
        auto request = request_for(KHAOZ_GPU_WINDOW_COCOA);
        request.startup.backend = KHAOZ_GPU_BACKEND_METAL;
        request.flags |= static_cast<uint32_t>(KHAOZ_GPU_WINDOW_ADMISSION_ONLY);
        khaoz_gpu_handle token = 1;
        khaoz_gpu_refusal refusal{};
        khaoz_status status{};
        std::thread worker{[&] { status = khaoz_gpu_device_create_windowed(&request, &token, &refusal); }};
        worker.join();
        CHECK(status == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(token == 0);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_THREAD);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_COCOA);
        CHECK(refusal.invalid_value == KHAOZ_GPU_BACKEND_METAL);
    }
#endif

    TEST_CASE("WindowLeaseRetainsOnlyProviderOwnedWindows") {
        test_host state;
        auto host = retained_host(state);
        {
            const window_lease lease{host, KHAOZ_GPU_WINDOW_XLIB};
            CHECK(state.lifetime == test_host::state::held);
        }
        CHECK(state.lifetime == test_host::state::released);
        state.lifetime = test_host::state::available;
        host.retain = nullptr;
        host.release = nullptr;
        {
            const window_lease lease{host, KHAOZ_GPU_WINDOW_XLIB};
            CHECK(lease.host().window == host.window);
        }
        CHECK(state.lifetime == test_host::state::available);
    }

    TEST_CASE("WindowLeaseRejectsTheWrongOwnerThread") {
        test_host state;
        const auto host = retained_host(state);
        {
            const window_lease lease{host, KHAOZ_GPU_WINDOW_XLIB};
            REQUIRE(lease.vulkan_extensions().size() == 2);
            khaoz_gpu_refusal acquire_refusal{};
            khaoz_gpu_refusal use_refusal{};
            khaoz_status acquire_status{};
            khaoz_status use_status{};
            std::thread peer([&] {
                acquire_status = call(&acquire_refusal, [&] { const window_lease refused{host, host.kind}; });
                use_status = call(&use_refusal, [&] { static_cast<void>(lease.vulkan_extensions()); });
            });
            peer.join();
            CHECK(acquire_status == KHAOZ_ERROR_WRONG_OWNER);
            CHECK(use_status == KHAOZ_ERROR_WRONG_OWNER);
            CHECK(acquire_refusal.reason == KHAOZ_GPU_REASON_WINDOW_THREAD);
            CHECK(acquire_refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
            CHECK(use_refusal.reason == KHAOZ_GPU_REASON_WINDOW_THREAD);
            CHECK(use_refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
            CHECK(lease.vulkan_extensions().back() == std::string_view{"VK_KHR_xlib_surface"});
        }
        CHECK(state.lifetime == test_host::state::released);
    }

    TEST_CASE("WindowLeaseRejectsAProviderKindMismatch") {
        test_host state;
        const auto host = retained_host(state);
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { const window_lease rejected{host, KHAOZ_GPU_WINDOW_WAYLAND}; }) ==
              KHAOZ_ERROR_WRONG_KIND);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_KIND);
        CHECK(refusal.expected_kind == KHAOZ_GPU_WINDOW_WAYLAND);
        CHECK(refusal.actual_kind == KHAOZ_GPU_WINDOW_XLIB);
        CHECK(state.lifetime == test_host::state::available);
        const window_lease accepted{host, host.kind};
        CHECK(accepted.host().kind == KHAOZ_GPU_WINDOW_XLIB);
    }

    TEST_CASE("WindowLeasePublishesASameSizeRestore") {
        test_host state;
        const window_lease lease{retained_host(state), KHAOZ_GPU_WINDOW_XLIB};
        const auto hidden = lease.drawable();
        CHECK_FALSE(hidden.available);
        REQUIRE(hidden.width != 0);
        REQUIRE(hidden.height != 0);
        state.drawable.available = true;
        ++state.drawable.sequence;
        const auto restored = lease.drawable();
        CHECK(restored.available);
        CHECK(restored.sequence == hidden.sequence + 1);
        CHECK(restored.width == hidden.width);
        CHECK(restored.height == hidden.height);
    }

    TEST_CASE("WindowLeaseAcceptsACocoaViewOrLayer") {
        test_host state;
        auto host = retained_host(state, KHAOZ_GPU_WINDOW_COCOA);
        host.cocoa = nullptr;
        {
            const window_lease unavailable{host, host.kind};
            khaoz_gpu_refusal refusal{};
            CHECK(call(&refusal, [&] { static_cast<void>(unavailable.cocoa_target()); }) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_COCOA_UNAVAILABLE);
        }
        state.lifetime = test_host::state::available;
        SUBCASE("content view") {
            host.cocoa = [](const window_host& value) {
                return cocoa_window_target{cocoa_target_kind::content_view, value.context};
            };
            const window_lease view{host, host.kind};
            CHECK(view.cocoa_target().kind == cocoa_target_kind::content_view);
            CHECK(view.cocoa_target().target == &state);
        }
        SUBCASE("provider layer") {
            host.cocoa = [](const window_host& value) {
                return cocoa_window_target{cocoa_target_kind::metal_layer, value.context};
            };
            const window_lease layer{host, host.kind};
            CHECK(layer.cocoa_target().kind == cocoa_target_kind::metal_layer);
            CHECK(layer.cocoa_target().target == &state);
        }
    }

    TEST_CASE("WindowSurfaceUnwindsBeforeInstanceAndLease") {
        test_host state;
        const VkAllocationCallbacks allocator{};
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  const window_lease window{retained_host(state), KHAOZ_GPU_WINDOW_XLIB};
                  const instance_scope gpu_instance{state};
                  const vulkan_surface gpu_surface{window, loader, instance(), &allocator};
                  REQUIRE(gpu_surface.get() == surface());
                  REQUIRE(state.surface_live);
                  refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_ADAPTER, "No presenting adapter");
              }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_ADAPTER);
        CHECK_FALSE(state.surface_live);
        CHECK(state.lifetime == test_host::state::released);
    }

    TEST_CASE("WindowLeaseRollsBackAnAcquiredHold") {
        test_host state;
        const auto host = retained_host(state);
        {
            const window_lease control{host, host.kind};
            CHECK(state.lifetime == test_host::state::held);
        }
        REQUIRE(state.lifetime == test_host::state::released);
        state.lifetime = test_host::state::available;
        state.retain_fails = true;
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] { const window_lease refused{host, host.kind}; }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_ADAPTER);
        CHECK(state.lifetime == test_host::state::released);
    }

    TEST_CASE("WindowSurfaceRollsBackCreationBeforeOwnershipTransfers") {
        test_host state;
        const auto host = retained_host(state);
        const window_lease lease{host, host.kind};
        const VkAllocationCallbacks allocator{};
        {
            const vulkan_surface control{lease, loader, instance(), &allocator};
            CHECK(control.get() == surface());
            CHECK(state.surface_live);
        }
        REQUIRE_FALSE(state.surface_live);

        khaoz_gpu_refusal refusal{};
        SUBCASE("provider returns a failed result") {
            state.fail_surface = test_host::surface_failure::provide_error;
            CHECK(call(&refusal, [&] { const vulkan_surface refused{lease, loader, instance(), &allocator}; }) ==
                  KHAOZ_ERROR_INTERNAL);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_DRIVER);
            CHECK(refusal.driver_result == VK_ERROR_SURFACE_LOST_KHR);
            CHECK(refusal.driver_call == std::string_view{"vkCreateXlibSurfaceKHR"});
        }
        SUBCASE("provider throws after creating the child") {
            state.fail_surface = test_host::surface_failure::throw_after_creation;
            CHECK(call(&refusal, [&] { const vulkan_surface refused{lease, loader, instance(), &allocator}; }) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_GPU_REASON_ADAPTER);
        }
        CHECK_FALSE(state.surface_live);
        CHECK(state.lifetime == test_host::state::held);
    }

    TEST_CASE("ForeignSurfaceDoesNotDestroyOutputFromAFailedDriverCall") {
        test_host state;
        auto host = retained_host(state);
        host.vulkan.destroy = nullptr;
        host.vulkan.create = [](const window_host& value, PFN_vkGetInstanceProcAddr proc, VkInstance object,
                                const VkAllocationCallbacks* allocator, VkSurfaceKHR* out) {
            using create = decltype(&foreign_surface_driver::create);
            return create_foreign_surface<create>(value, proc, object, allocator, out, VkInstanceCreateInfo{},
                                                  "vkCreateXlibSurfaceKHR");
        };
        foreign_surface_driver driver;
        VkAllocationCallbacks allocator{};
        allocator.pUserData = &driver;
        const window_lease lease{host, host.kind};
        {
            const vulkan_surface valid{lease, foreign_surface_driver::load, instance(), &allocator};
            REQUIRE(valid.get() == surface());
        }
        REQUIRE(driver.destroyed == surface());

        driver.destroyed = VK_NULL_HANDLE;
        driver.fail = true;
        khaoz_gpu_refusal refusal{};
        CHECK(call(&refusal, [&] {
                  const vulkan_surface failed{lease, foreign_surface_driver::load, instance(), &allocator};
              }) == KHAOZ_ERROR_INTERNAL);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DRIVER);
        CHECK(refusal.driver_result == VK_ERROR_SURFACE_LOST_KHR);
        CHECK(refusal.driver_call == std::string_view{"vkCreateXlibSurfaceKHR"});
        CHECK(driver.destroyed == VK_NULL_HANDLE);
    }

    TEST_CASE("WindowSurfaceCanUseInstanceDestroy") {
        test_host state;
        auto host = retained_host(state);
        host.vulkan.create = [](const window_host&, PFN_vkGetInstanceProcAddr, VkInstance, const VkAllocationCallbacks*,
                                VkSurfaceKHR* output) {
            *output = surface();
            return surface_creation_result{VK_SUCCESS, "vkCreateXlibSurfaceKHR"};
        };
        host.vulkan.destroy = nullptr;
        const window_lease lease{host, host.kind};
        khaoz_gpu_refusal refusal{};
        VkAllocationCallbacks allocator{};
        allocator.pUserData = &state;
        CHECK(call(&refusal, [&] { const vulkan_surface unavailable{lease, loader, instance(), &allocator}; }) ==
              KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_SURFACE_UNAVAILABLE);
        CHECK(refusal.actual_kind == host.kind);
        struct fallback {
            static VKAPI_ATTR void VKAPI_CALL destroy(VkInstance object, VkSurfaceKHR child,
                                                      const VkAllocationCallbacks* allocator) {
                CHECK(object == instance());
                CHECK(child == surface());
                CHECK(allocator != nullptr);
                if (allocator != nullptr) {
                    auto& child_owner = *static_cast<test_host*>(allocator->pUserData);
                    CHECK(child_owner.surface_live);
                    child_owner.surface_live = false;
                }
            }
            static VKAPI_ATTR PFN_vkVoidFunction VKAPI_CALL resolve(VkInstance, const char* name) {
                if (std::strcmp(name, "vkDestroySurfaceKHR") == 0)
                    // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast) The mock returns the loader's erased function type.
                    return std::bit_cast<PFN_vkVoidFunction>(&destroy);
                return nullptr;
            }
        };
        {
            const vulkan_surface owned{lease, fallback::resolve, instance(), &allocator};
            CHECK(owned.get() == surface());
            state.surface_live = true;
        }
        CHECK_FALSE(state.surface_live);
    }
}
