#include "counted_allocations.hpp"
#include "gltf_test_models.hpp"
#include "khaoz/khaoz_gltf.h"
#include "render/gltf/animations.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/skeleton.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <latch>
#include <new>
#include <optional>
#include <span>
#include <thread>
#include <vector>

// Memory that runs out comes out of the reader as std::bad_alloc and is never taken for a fault of the file. This
// executable replaces operator new, so it holds nothing else.
namespace {

using namespace khaoz::test::gltf;

constexpr std::size_t most_allocations = 20'000;

struct outcome {
    bool out_of_memory = false;
    std::optional<refusal_reason> refused;
};

// Every call that reads skins, clips or the coverage record out of a loaded document.
void read_rig(const loaded_document& document, work_count& work) {
    constexpr khaoz::fp::runtime_math math{true, true};
    static_cast<void>(load_skinned(document, math, work));
    coverage_source skinned;
    static_cast<void>(load_skinned_part_geometry(document, math, work, {}, &skinned));
    coverage_source rigid;
    static_cast<void>(load_material_parts(document, math, work, {}, &rigid));
    static_cast<void>(load_skinned_part_indices(document, work));
    static_cast<void>(load_attachment_skeleton(document, math, work));
    static_cast<void>(read_animations(document, work));
}

outcome load_model(const std::vector<std::byte>& file, bool rigged) {
    static const std::array<std::byte, 4> png{std::byte{0x89}, std::byte{0x50}, std::byte{0x4E}, std::byte{0x47}};
    outcome result;
    try {
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        const std::vector<std::span<const std::byte>> files(opened.requests.size(), png);
        const loaded_document document = load_document(std::move(opened), files, work);
        if (rigged)
            read_rig(document, work);
    } catch (const std::bad_alloc&) {
        result.out_of_memory = true;
    } catch (const khaoz::render::gltf::refused& thrown) {
        result.refused = thrown.record().reason;
    }
    return result;
}

// Each allocation of the call fails in turn, until the call makes fewer than that.
void fail_each_allocation(const std::vector<std::byte>& file, bool rigged) {
    for (std::size_t allowed = 0;; ++allowed) {
        REQUIRE(allowed < most_allocations);
        CAPTURE(allowed);
        const std::ptrdiff_t live = khaoz::test::live_allocations();
        khaoz::test::fail_allocation_after(allowed);
        const outcome result = load_model(file, rigged);
        const bool failed = !khaoz::test::allocation_failure_pending();
        khaoz::test::cancel_allocation_failure();
        CHECK(khaoz::test::live_allocations() == live);
        if (!failed) {
            CHECK_FALSE(result.out_of_memory);
            CHECK_FALSE(result.refused);
            return;
        }
        CHECK(result.out_of_memory);
    }
}

struct abi_document {
    khaoz_gltf_token token = 0;

    abi_document() = default;
    abi_document(const abi_document&) = delete;
    abi_document& operator=(const abi_document&) = delete;
    ~abi_document() {
        if (token != 0)
            static_cast<void>(khaoz_gltf_release(token, nullptr));
    }
};

khaoz_gltf_open_desc open_desc(std::span<const std::byte> file, uint32_t flags) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Unsigned characters can inspect byte storage.
    const khaoz_gltf_file input{reinterpret_cast<const uint8_t*>(file.data()), file.size()};
    return {sizeof(khaoz_gltf_open_desc), KHAOZ_GLTF_DESCRIPTOR_VERSION, input, flags, 0};
}

khaoz_status use_abi(const std::vector<std::byte>& file, khaoz_gltf_refusal& refusal) {
    abi_document document;
    const auto open = open_desc(file, KHAOZ_GLTF_OPEN_FILES);
    if (const auto status = khaoz_gltf_open(&open, &document.token, &refusal); status != KHAOZ_OK)
        return status;
    khaoz_gltf_request_counts requests{};
    khaoz_gltf_request row{};
    std::array<uint8_t, 64> text{};
    if (const auto status =
            khaoz_gltf_requests(document.token, &row, 1, text.data(), count_of(text), &requests, &refusal);
        status != KHAOZ_OK)
        return status;
    const std::array<uint8_t, 12> png{0x89, 0x50, 0x4E, 0x47};
    const khaoz_gltf_file input{png.data(), png.size()};
    if (const auto status = khaoz_gltf_load(document.token, &input, 1, &refusal); status != KHAOZ_OK)
        return status;
    khaoz_gltf_surface_counts surfaces{};
    std::array<khaoz_gltf_image, 3> images{};
    khaoz_gltf_material material{};
    if (const auto status =
            khaoz_gltf_surfaces(document.token, images.data(), count_of(images), &material, 1, &surfaces, &refusal);
        status != KHAOZ_OK)
        return status;
    constexpr uint32_t kinds = uint32_t{KHAOZ_GLTF_SCENE} | KHAOZ_GLTF_GROUPS | KHAOZ_GLTF_RIGID_PARTS |
                               KHAOZ_GLTF_SKINNED_FLAT | KHAOZ_GLTF_SKINNED_PARTS | KHAOZ_GLTF_PART_INDICES |
                               KHAOZ_GLTF_SKELETON | KHAOZ_GLTF_CLIPS | KHAOZ_GLTF_COVERAGE;
    khaoz_gltf_build_desc build{sizeof(build), KHAOZ_GLTF_DESCRIPTOR_VERSION, kinds, 1, 0, 0, nullptr};
    khaoz_gltf_counts counts{};
    if (const auto status = khaoz_gltf_build(document.token, &build, &counts, &refusal); status != KHAOZ_OK)
        return status;
    build.kinds = KHAOZ_GLTF_NAMED_NODES;
    if (const auto status = khaoz_gltf_build(document.token, &build, &counts, &refusal); status != KHAOZ_OK)
        return status;
    khaoz_gltf_buffers output{};
    output.size = sizeof(output);
    output.version = KHAOZ_GLTF_DESCRIPTOR_VERSION;
    if (const auto status = khaoz_gltf_read(document.token, &output, &refusal); status != KHAOZ_OK)
        return status;
    const auto released = document.token;
    document.token = 0;
    return khaoz_gltf_release(released, &refusal);
}

struct allocation_gate {
    std::latch waiting{1};
    std::latch resume{1};
    bool paused = false;

    static void pause(void* context) {
        auto& gate = *static_cast<allocation_gate*>(context);
        gate.paused = true;
        gate.waiting.count_down();
        gate.resume.wait();
    }
};

} // namespace

TEST_SUITE("RenderGltfMemory") {
    TEST_CASE("EveryFailedAllocationComesOutAsOutOfMemory") {
        fail_each_allocation(model_file(rich_json(), rich_binary()), true);
        fail_each_allocation(model_file(varied_json(), varied_binary()), true);
        // A label and a path that no string holds without an allocation, and a buffer in a file.
        fail_each_allocation(model_file(R"({"asset":{"version":"2.0"},
"nodes":[{"name":"a label that is longer than any string holds in itself"}],
"buffers":[{"byteLength":4,"uri":"a-folder-with-a-long-name/a-buffer-with-a-long-name.bin"}]})"),
                             false);
    }
    TEST_CASE("EveryAllocationFailureAtTheAbiReturnsOutOfMemory") {
        const auto file = model_file(rich_json(), rich_binary());
        khaoz_gltf_refusal baseline{};
        REQUIRE(use_abi(file, baseline) == KHAOZ_OK);
        for (std::size_t allowed = 0;; ++allowed) {
            REQUIRE(allowed < most_allocations);
            CAPTURE(allowed);
            const auto live = khaoz::test::live_allocations();
            khaoz_gltf_refusal refusal{};
            khaoz::test::fail_allocation_after(allowed);
            const auto status = use_abi(file, refusal);
            const bool failed = !khaoz::test::allocation_failure_pending();
            khaoz::test::cancel_allocation_failure();
            CHECK(khaoz::test::live_allocations() == live);
            if (!failed) {
                REQUIRE(status == KHAOZ_OK);
                break;
            }
            REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(refusal.reason == KHAOZ_GLTF_REASON_HOST_ALLOCATION);
        }
    }

    TEST_CASE("AClaimedTokenReturnsBusyWhileAnotherTokenKeepsWorking") {
        const auto file = model_file(R"({"asset":{"version":"2.0"},"nodes":[{"name":"root"}]})");
        const auto open = open_desc(file, KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL);
        abi_document first;
        abi_document second;
        REQUIRE(khaoz_gltf_open(&open, &first.token, nullptr) == KHAOZ_OK);
        REQUIRE(khaoz_gltf_open(&open, &second.token, nullptr) == KHAOZ_OK);
        const khaoz_gltf_build_desc build{sizeof(build), KHAOZ_GLTF_DESCRIPTOR_VERSION, KHAOZ_GLTF_NAMED_NODES, 0, 0, 0,
                                          nullptr};
        allocation_gate gate;
        khaoz_status first_status = KHAOZ_ERROR_INTERNAL;
        std::thread worker([&] {
            khaoz_gltf_counts counts{};
            khaoz::test::on_next_allocation(allocation_gate::pause, &gate);
            first_status = khaoz_gltf_build(first.token, &build, &counts, nullptr);
            if (!gate.paused) {
                khaoz::test::on_next_allocation(nullptr, nullptr);
                gate.waiting.count_down();
            }
        });
        gate.waiting.wait();
        khaoz_gltf_request_counts requests{};
        khaoz_gltf_refusal request_refusal{};
        const auto request_status =
            khaoz_gltf_requests(first.token, nullptr, 0, nullptr, 0, &requests, &request_refusal);
        khaoz_gltf_refusal refusal{};
        const auto release_status = khaoz_gltf_release(first.token, &refusal);
        khaoz_gltf_counts counts{};
        const auto other_status = khaoz_gltf_build(second.token, &build, &counts, nullptr);
        gate.resume.count_down();
        worker.join();
        REQUIRE(gate.paused);
        CHECK(request_status == KHAOZ_ERROR_FAULTED);
        CHECK(request_refusal.reason == KHAOZ_GLTF_REASON_BUSY);
        CHECK(release_status == KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GLTF_REASON_BUSY);
        CHECK(other_status == KHAOZ_OK);
        CHECK(first_status == KHAOZ_OK);
    }
}
