#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/validation_delivery.hpp"

#include <cstring>
#include <memory>
#include <optional>

namespace {
using namespace khaoz::gpu;

template <class T> T record() {
    T value{};
    value.size = sizeof(T);
    value.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    return value;
}

struct unimplemented_backend : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::metal; }
    void require_call(khaoz_gpu_handle) override {}
};

struct query_backend : unimplemented_backend {
    khaoz_gpu_device_info_v3 describe_capabilities(khaoz_gpu_handle owner) override {
        auto info = record<khaoz_gpu_device_info_v3>();
        info.max_storage_buffer_range_bytes = static_cast<uint32_t>(owner);
        return info;
    }

    resolve_textures inspect_resolve(resolve_recording target, const khaoz_gpu_texture_resolve_desc& request) override {
        return {*registry().get<resolve_texture>(target.owner, request.source, KHAOZ_GPU_KIND_TEXTURE),
                *registry().get<resolve_texture>(target.owner, request.destination, KHAOZ_GPU_KIND_TEXTURE), recording};
    }

    bool recording = true;
};

struct resolving_backend final : query_backend {
    void resolve(resolve_recording target, const khaoz_gpu_texture_resolve_desc& request) override {
        recorded = target.commands;
        resolved = request;
    }

    khaoz_gpu_handle recorded{};
    khaoz_gpu_texture_resolve_desc resolved{};
};

template <class Backend = resolving_backend> struct fixture {
    ~fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    khaoz_gpu_handle texture(uint32_t width, uint32_t samples, uint32_t usage = KHAOZ_GPU_TEXTURE_RENDER_TARGET) const {
        const resolve_texture shape{width, 8, KHAOZ_GPU_FORMAT_RGBA8_UNORM, usage, samples};
        return registry().add(owner, KHAOZ_GPU_KIND_TEXTURE, std::make_shared<resolve_texture>(shape));
    }

    khaoz_status resolve() { return khaoz_gpu_commands_resolve_texture(owner, commands, &request, &refusal); }

    std::shared_ptr<Backend> backend{std::make_shared<Backend>()};
    khaoz_gpu_handle owner{registry().add_device(backend)};
    khaoz_gpu_handle commands{registry().add(owner, KHAOZ_GPU_KIND_COMMANDS, std::make_shared<int>())};
    khaoz_gpu_texture_resolve_desc request{sizeof(request), KHAOZ_GPU_DESCRIPTOR_VERSION, texture(8, 4), texture(8, 1),
                                           1};
    khaoz_gpu_refusal refusal{};
};
} // namespace

TEST_SUITE("GpuCapabilityContract") {
    TEST_CASE("CapabilityDescriptionRoutesToTheOwner") {
        fixture first;
        fixture second;
        auto info = record<khaoz_gpu_device_info_v3>();
        REQUIRE(khaoz_gpu_device_describe_v3(second.owner, &info, &second.refusal) == KHAOZ_OK);
        CHECK(info.max_storage_buffer_range_bytes == static_cast<uint32_t>(second.owner));
        CHECK(info.size == sizeof(info));
        CHECK(info.version == KHAOZ_GPU_DESCRIPTOR_VERSION);
    }

    TEST_CASE("CapabilityDescriptionReportsDefaultBackendRefusal") {
        fixture<unimplemented_backend> live;
        auto info = record<khaoz_gpu_device_info_v3>();
        CHECK(khaoz_gpu_device_describe_v3(live.owner, &info, &live.refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("CapabilityDescriptionRejectsValidationReentry") {
        fixture live;
        auto info = record<khaoz_gpu_device_info_v3>();
        const validation_delivery callback{live.owner};
        CHECK(khaoz_gpu_device_describe_v3(live.owner, &info, &live.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("CapabilityDescriptionRejectsStaleDevice") {
        fixture live;
        const auto expired = registry().add_device(std::make_shared<query_backend>());
        registry().detach_device(expired);
        auto info = record<khaoz_gpu_device_info_v3>();
        CHECK(khaoz_gpu_device_describe_v3(expired, &info, &live.refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == expired);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE));
    }

    TEST_CASE("CapabilityDescriptionRejectsWrongKind") {
        fixture live;
        auto info = record<khaoz_gpu_device_info_v3>();
        CHECK(khaoz_gpu_device_describe_v3(live.commands, &info, &live.refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.commands);
        CHECK(live.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_COMMANDS));
    }

    TEST_CASE("CapabilityDescriptionRejectsWrongSize") {
        fixture live;
        auto info = record<khaoz_gpu_device_info_v3>();
        info.size = sizeof(khaoz_gpu_device_info_v2);
        info.timestamp_period_bits = 0xcafeu;
        CHECK(khaoz_gpu_device_describe_v3(live.owner, &info, &live.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(info.size == sizeof(khaoz_gpu_device_info_v2));
        CHECK(info.timestamp_period_bits == 0xcafeu);
    }

    TEST_CASE("CapabilityDescriptionRejectsWrongVersion") {
        fixture live;
        auto info = record<khaoz_gpu_device_info_v3>();
        ++info.version;
        info.timestamp_period_bits = 0xfaceu;
        CHECK(khaoz_gpu_device_describe_v3(live.owner, &info, &live.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(info.version == KHAOZ_GPU_DESCRIPTOR_VERSION + 1u);
        CHECK(info.timestamp_period_bits == 0xfaceu);
    }

    TEST_CASE("CapabilityDescriptionV4PreservesRefusedOutput") {
        fixture live;
        const auto control = record<khaoz_gpu_device_info_v4>();
        auto admitted = control;
        REQUIRE(khaoz_gpu_device_describe_v4(live.owner, &admitted, &live.refusal) == KHAOZ_OK);
        auto info = control;
        info.backend = 0xfaceu;
        info.capabilities.timestamp_period_bits = 0xcafeu;
        auto token = live.owner;
        auto status = KHAOZ_ERROR_INVALID_ARGUMENT;
        auto reason = KHAOZ_GPU_REASON_DESCRIPTOR;
        auto* output = &info;
        std::optional<validation_delivery> callback;
        SUBCASE("Null description") { output = nullptr; }
        SUBCASE("Short description") { info.size = sizeof(khaoz_gpu_device_info_v3); }
        SUBCASE("Unknown version") { ++info.version; }
        SUBCASE("Stale token") {
            token = registry().add_device(std::make_shared<query_backend>());
            registry().detach_device(token);
            status = KHAOZ_ERROR_STALE_HANDLE;
            reason = KHAOZ_GPU_REASON_STALE;
        }
        SUBCASE("Resource token") {
            token = live.commands;
            status = KHAOZ_ERROR_WRONG_KIND;
            reason = KHAOZ_GPU_REASON_KIND;
        }
        SUBCASE("Validation reentry") {
            callback.emplace(live.owner);
            reason = KHAOZ_GPU_REASON_VALIDATION_REENTRY;
        }
        const auto before = info;
        CHECK(khaoz_gpu_device_describe_v4(token, output, &live.refusal) == status);
        CHECK(live.refusal.reason == abi_u32(reason));
        CHECK(std::memcmp(&info, &before, sizeof(info)) == 0);
    }

    TEST_CASE("ResolveRoutesBothStoreActions") {
        fixture live;
        for (const auto preserve : {1u, 0u}) {
            live.request.preserve_source = preserve;
            REQUIRE(live.resolve() == KHAOZ_OK);
            CHECK(live.backend->recorded == live.commands);
            CHECK(live.backend->resolved.source == live.request.source);
            CHECK(live.backend->resolved.destination == live.request.destination);
            CHECK(live.backend->resolved.preserve_source == preserve);
        }
    }

    TEST_CASE("ResolveReportsDefaultBackendRefusal") {
        fixture<query_backend> live;
        CHECK(live.resolve() == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_UNSUPPORTED));
        CHECK(live.refusal.subject == live.commands);
    }

    TEST_CASE("ResolveRejectsWrongSize") {
        fixture live;
        live.request.size = offsetof(khaoz_gpu_texture_resolve_desc, preserve_source);
        live.request.preserve_source = 2;
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.backend->recorded == 0);
    }

    TEST_CASE("ResolveRejectsWrongVersion") {
        fixture live;
        ++live.request.version;
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
        CHECK(live.backend->recorded == 0);
    }

    TEST_CASE("ResolveRejectsStaleTexture") {
        fixture live;
        registry().remove(live.owner, live.request.source);
        CHECK(live.resolve() == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(live.refusal.subject == live.request.source);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_TEXTURE));
    }

    TEST_CASE("ResolveRejectsWrongKind") {
        fixture live;
        live.request.destination = live.commands;
        CHECK(live.resolve() == KHAOZ_ERROR_WRONG_KIND);
        CHECK(live.refusal.subject == live.commands);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_TEXTURE));
        CHECK(live.refusal.actual_kind == abi_u32(KHAOZ_GPU_KIND_COMMANDS));
    }

    TEST_CASE("ResolveRejectsForeignTexture") {
        fixture first;
        fixture second;
        first.request.destination = second.request.destination;
        CHECK(first.resolve() == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(first.refusal.subject == first.request.destination);
        CHECK(first.refusal.expected_owner == first.owner);
        CHECK(first.refusal.actual_owner == second.owner);
    }

    TEST_CASE("ResolveRejectsNonBooleanPreservation") {
        fixture live;
        live.request.preserve_source = 2;
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT));
        CHECK(live.refusal.invalid_value == live.request.preserve_source);
    }

    TEST_CASE("ResolveRejectsValidationReentry") {
        fixture live;
        const validation_delivery callback{live.owner};
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_VALIDATION_REENTRY));
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("ResolveRejectsAnInactiveRecording") {
        fixture live;
        live.backend->recording = false;
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_NOT_RECORDING));
        CHECK(live.refusal.subject == live.commands);
    }

    TEST_CASE("ResolveRejectsShapeMismatch") {
        fixture live;
        live.request.destination = live.texture(9, 1);
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_RESOLVE_SHAPE));
        CHECK(live.refusal.subject == live.request.destination);

        live.backend->recording = false;
        CHECK(live.resolve() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_RESOLVE_SHAPE));
    }
}
