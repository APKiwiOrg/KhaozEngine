#include "gpu/vulkan/buffer_copy_dependencies.hpp"
#include "gpu/vulkan/shader_access_tracker.hpp"

#include <doctest/doctest.h>

#include <bit>

using namespace khaoz::vulkan;

TEST_SUITE("GpuAbi") {
    TEST_CASE("ShaderStorageBarriersDependOnThePreviousAccess") {
        constexpr auto read = storage_access::read;
        constexpr auto write = storage_access::write;
        auto previous = read;
        auto next = read;
        bool dependency{};
        SUBCASE("read after read") {}
        SUBCASE("read after write") {
            previous = write;
            dependency = true;
        }
        SUBCASE("write after read") {
            next = write;
            dependency = true;
        }
        SUBCASE("write after write") {
            previous = write;
            next = write;
            dependency = true;
        }

        const auto buffer = std::bit_cast<VkBuffer>(uint64_t{1});
        const auto unrelated = std::bit_cast<VkBuffer>(uint64_t{2});
        shader_access_tracker tracker;
        CHECK_FALSE(tracker.needs_barrier(buffer, next));
        tracker.note_access(buffer, previous);
        CHECK(tracker.needs_barrier(buffer, next) == dependency);
        CHECK_FALSE(tracker.needs_barrier(unrelated, next));
    }

    TEST_CASE("ShaderStorageImagesOrderLaterAccessToTheSameImage") {
        const auto image = std::bit_cast<VkImage>(uint64_t{1});
        const auto unrelated = std::bit_cast<VkImage>(uint64_t{2});
        shader_access_tracker tracker;
        CHECK_FALSE(tracker.needs_barrier(image));
        tracker.note_access(image);
        CHECK(tracker.needs_barrier(image));
        CHECK_FALSE(tracker.needs_barrier(unrelated));
    }

    TEST_CASE("StagingCopiesOrderShaderWritesToTheSourceRange") {
        const auto source = std::bit_cast<VkBuffer>(uint64_t{1});
        const auto staging = std::bit_cast<VkBuffer>(uint64_t{2});
        constexpr VkBufferCopy copy{4, 8, 12};
        const auto transfer = prepare_buffer_copy({{source, 0}, {staging, KHAOZ_GPU_BUFFER_STAGING}}, copy);
        CHECK(transfer.count == 0);

        const auto storage = prepare_buffer_copy(
            {{source, KHAOZ_GPU_BUFFER_STRUCTURED_WRITE}, {staging, KHAOZ_GPU_BUFFER_STAGING}}, copy);
        REQUIRE(storage.count == 1);
        const auto& barrier = storage.barriers.front();
        CHECK(barrier.buffer == source);
        CHECK(barrier.offset == copy.srcOffset);
        CHECK(barrier.size == copy.size);
        CHECK((barrier.srcStageMask & VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT) != 0);
        CHECK((barrier.srcStageMask & VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT) != 0);
        CHECK((barrier.srcAccessMask & VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT) != 0);
        CHECK((barrier.dstStageMask & VK_PIPELINE_STAGE_2_COPY_BIT) != 0);
        CHECK((barrier.dstAccessMask & VK_ACCESS_2_TRANSFER_READ_BIT) != 0);
    }

    TEST_CASE("StorageDependenciesCoverBothShaderBindPoints") {
        const auto barrier = shader_access_tracker::dependency();
        constexpr auto stages = VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT;
        constexpr auto destination = VK_ACCESS_2_SHADER_READ_BIT | VK_ACCESS_2_SHADER_WRITE_BIT;
        CHECK((barrier.srcStageMask & stages) == stages);
        CHECK((barrier.dstStageMask & stages) == stages);
        CHECK((barrier.srcAccessMask & VK_ACCESS_2_SHADER_WRITE_BIT) != 0);
        CHECK((barrier.dstAccessMask & destination) == destination);
    }
}
