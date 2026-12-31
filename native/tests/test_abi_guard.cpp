#include <doctest/doctest.h>
#include <ostream>

#include "abi/abi_guard.hpp"
#include "doctest_skip.hpp"
#include "khaoz/khaoz_native.h"

#include <array>
#include <cstdint>
#include <cstring>
#include <exception>
#include <memory_resource>
#include <new>
#include <stdexcept>
#include <string>
#include <string_view>
#include <thread>

TEST_SUITE_BEGIN("abi");

TEST_CASE("guard returns KHAOZ_OK when the body returns KHAOZ_OK") {
    CHECK(khaoz::abi::guard([] { return KHAOZ_OK; }) == KHAOZ_OK);
}

#if defined(__x86_64__)
namespace {

constexpr std::uint64_t upper_mark = 0x5A5A5A5A5A5A5A5AU;

void mark_upper_half() noexcept {
    __asm__ volatile("vmovq %0, %%xmm15\n\tvinsertf128 $1, %%xmm15, %%ymm15, %%ymm15" : : "r"(upper_mark) : "xmm15");
}

std::uint64_t upper_half() noexcept {
    std::uint64_t value = 0;
    __asm__ volatile("vextractf128 $1, %%ymm15, %%xmm15\n\tvmovq %%xmm15, %0" : "=r"(value) : : "xmm15");
    return value;
}

} // namespace

TEST_CASE("guard clears the upper register halves that a caller left in use" * doctest::test_suite("abi_registers")) {
    if (!khaoz::abi::processor_has_avx) {
        khaoz::test::skip_case("This processor has no AVX.");
        return;
    }
    mark_upper_half();
    const auto left = upper_half();
    REQUIRE(left == upper_mark);

    mark_upper_half();
    std::uint64_t found = upper_mark;
    const auto status = khaoz::abi::guard([&found] {
        found = upper_half();
        return KHAOZ_OK;
    });
    CHECK(status == KHAOZ_OK);
    CHECK(found == 0);
}
#endif

TEST_CASE("guard reports an out-of-memory error on a thread's first ABI call") {
    khaoz_status result = KHAOZ_OK;
    std::size_t length = 0;
    std::array<char, 2> message{};
    std::thread worker([&] {
        result = khaoz::abi::guard([]() -> khaoz_status { throw std::bad_alloc(); });
        length = khaoz_last_error_message(message.data(), static_cast<uint32_t>(message.size()));
    });
    worker.join();

    CHECK(result == KHAOZ_ERROR_OUT_OF_MEMORY);
    CHECK(length > 0);
    CHECK(message[0] != '\0');
    CHECK(message[1] == '\0');
}

TEST_CASE("guard records the message from std::runtime_error") {
    const std::runtime_error error("runtime failure");
    CHECK(khaoz::abi::guard([&error]() -> khaoz_status { throw error; }) == KHAOZ_ERROR_INTERNAL);

    std::array<char, 64> message{};
    const auto length = khaoz_last_error_message(message.data(), static_cast<uint32_t>(message.size()));
    REQUIRE(length < message.size());
    CHECK(std::string_view(message.data(), length) == std::string_view(error.what()));
}

TEST_CASE("std::exception catches an allocation failure from the standard library") {
    try {
        auto* resource = std::pmr::null_memory_resource();
        void* memory = resource->allocate(1);
        resource->deallocate(memory, 1);
    } catch (const std::exception& error) {
        CHECK(dynamic_cast<const std::bad_alloc*>(&error) != nullptr);
        return;
    } catch (...) {
        FAIL("The allocation failure did not match std::exception");
    }
    FAIL("The null memory resource returned an allocation");
}

TEST_CASE("guard maps a non-standard exception to KHAOZ_ERROR_INTERNAL") {
    const auto error = std::make_exception_ptr(1);
    CHECK(khaoz::abi::guard([&error]() -> khaoz_status { std::rethrow_exception(error); }) == KHAOZ_ERROR_INTERNAL);
}

TEST_CASE("guard passes through a body's own error code unchanged") {
    CHECK(khaoz::abi::guard([] { return KHAOZ_ERROR_UNSUPPORTED; }) == KHAOZ_ERROR_UNSUPPORTED);
}

TEST_CASE("khaoz_last_error_message returns the full length when the buffer is too small and NUL-terminates") {
    const std::out_of_range error(std::string(2048, 'x'));
    REQUIRE(khaoz::abi::guard([&error]() -> khaoz_status { throw error; }) == KHAOZ_ERROR_INTERNAL);
    const auto length = static_cast<uint32_t>(std::strlen(error.what()));
    REQUIRE(length > 3u);
    REQUIRE(khaoz_last_error_message(nullptr, 0) == length);
    std::string full_message(length + 1, '#');
    REQUIRE(khaoz_last_error_message(full_message.data(), length + 1u) == length);
    CHECK(full_message[length - 1] != '#');
    CHECK(full_message.back() == '\0');

    std::array<char, 4> buffer{'?', '?', '?', '?'};
    CHECK(khaoz_last_error_message(buffer.data(), 0) == length);
    CHECK(buffer.front() == '?');
    CHECK(khaoz_last_error_message(buffer.data(), 3) == length);
    CHECK(std::string_view(buffer.data(), 2) == std::string_view(full_message.data(), 2));
    CHECK(buffer[2] == '\0');
    CHECK(buffer[3] == '?');
}

TEST_CASE("khaoz_last_error_message keeps errors on their originating thread") {
    const std::out_of_range main_error("main");
    REQUIRE(khaoz::abi::guard([&main_error]() -> khaoz_status { throw main_error; }) == KHAOZ_ERROR_INTERNAL);
    std::size_t worker_initial_length = 0;
    std::size_t worker_error_length = 0;
    const std::out_of_range worker_error("worker");
    std::thread worker([&] {
        worker_initial_length = khaoz_last_error_message(nullptr, 0);
        khaoz::abi::guard([&worker_error]() -> khaoz_status { throw worker_error; });
        worker_error_length = khaoz_last_error_message(nullptr, 0);
    });
    worker.join();

    CHECK(worker_initial_length == 0);
    CHECK(worker_error_length == std::strlen(worker_error.what()));
    CHECK(khaoz_last_error_message(nullptr, 0) == std::strlen(main_error.what()));
}

TEST_SUITE_END();
