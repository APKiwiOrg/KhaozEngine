#include <doctest/doctest.h>

#include "gpu/backend_device.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/validation_delivery.hpp"

#include <memory>

namespace {
using namespace khaoz::gpu;

struct unsupported_backend : backend_device {
    backend_kind backend() const noexcept override { return backend_kind::vulkan; }
    void require_call(khaoz_gpu_handle) override {}
};

struct clear_backend final : unsupported_backend {
    khaoz_gpu_attachment_clear_state read_attachment_clear_state(attachment_clear_target target) override {
        return {sizeof(khaoz_gpu_attachment_clear_state),
                KHAOZ_GPU_DESCRIPTOR_VERSION,
                target.commands,
                target.owner,
                1,
                0};
    }
};

template <class Backend = clear_backend> struct fixture {
    ~fixture() {
        call(nullptr, [&] { registry().detach_device(owner); });
    }

    khaoz_status read() { return khaoz_gpu_commands_read_attachment_clear_state(owner, commands, &state, &refusal); }

    void check_refusal(khaoz_status expected_status, khaoz_gpu_reason expected_reason) {
        const auto before = state;
        CHECK(read() == expected_status);
        CHECK(refusal.reason == abi_u32(expected_reason));
        CHECK(state.size == before.size);
        CHECK(state.version == before.version);
        CHECK(state.consumed_batches == before.consumed_batches);
        CHECK(state.pending_color_mask == before.pending_color_mask);
        CHECK(state.pending_depth_stencil == before.pending_depth_stencil);
        CHECK(state.reserved == before.reserved);
    }

    khaoz_gpu_handle owner{registry().add_device(std::make_shared<Backend>())};
    khaoz_gpu_handle commands{registry().add(owner, KHAOZ_GPU_KIND_COMMANDS, std::make_shared<int>())};
    khaoz_gpu_attachment_clear_state state{sizeof(state), KHAOZ_GPU_DESCRIPTOR_VERSION, 0xcafe, 0x1, 0, 0};
    khaoz_gpu_refusal refusal{};
};
} // namespace

TEST_SUITE("GpuAttachmentClearContract") {
    TEST_CASE("AttachmentClearStateRoutesToTheRequestedRecording") {
        fixture live;
        REQUIRE(live.read() == KHAOZ_OK);
        CHECK(live.state.consumed_batches == live.commands);
        CHECK(live.state.pending_color_mask == live.owner);
        CHECK(live.state.pending_depth_stencil == 1);
    }

    TEST_CASE("AttachmentClearStateRejectsUnsupportedBackends") {
        fixture<unsupported_backend> live;
        live.check_refusal(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED);
        CHECK(live.refusal.subject == live.commands);
    }

    TEST_CASE("AttachmentClearStateRejectsNullOutput") {
        fixture live;
        CHECK(khaoz_gpu_commands_read_attachment_clear_state(live.owner, live.commands, nullptr, &live.refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(live.refusal.reason == abi_u32(KHAOZ_GPU_REASON_DESCRIPTOR));
    }

    TEST_CASE("AttachmentClearStateRejectsWrongSize") {
        fixture live;
        --live.state.size;
        live.check_refusal(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("AttachmentClearStateRejectsWrongVersion") {
        fixture live;
        ++live.state.version;
        live.check_refusal(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR);
    }

    TEST_CASE("AttachmentClearStateRejectsValidationReentry") {
        fixture live;
        const validation_delivery callback{live.owner};
        live.check_refusal(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VALIDATION_REENTRY);
        CHECK(live.refusal.subject == live.owner);
    }

    TEST_CASE("AttachmentClearStateRejectsAReleasedRecording") {
        fixture live;
        registry().remove(live.owner, live.commands);
        live.check_refusal(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE);
        CHECK(live.refusal.subject == live.commands);
    }

    TEST_CASE("AttachmentClearStateRejectsTheWrongKind") {
        fixture live;
        live.commands = registry().add(live.owner, KHAOZ_GPU_KIND_BUFFER, std::make_shared<int>());
        live.check_refusal(KHAOZ_ERROR_WRONG_KIND, KHAOZ_GPU_REASON_KIND);
        CHECK(live.refusal.expected_kind == abi_u32(KHAOZ_GPU_KIND_COMMANDS));
    }

    TEST_CASE("AttachmentClearStateRejectsAForeignRecording") {
        fixture first;
        fixture second;
        first.commands = second.commands;
        first.check_refusal(KHAOZ_ERROR_WRONG_OWNER, KHAOZ_GPU_REASON_OWNER);
        CHECK(first.refusal.subject == second.commands);
        CHECK(first.refusal.expected_owner == first.owner);
        CHECK(first.refusal.actual_owner == second.owner);
    }
}
