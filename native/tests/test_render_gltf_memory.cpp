#include "counted_allocations.hpp"
#include "gltf_test_models.hpp"
#include "render/gltf/animations.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/skeleton.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <new>
#include <optional>
#include <span>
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
}
