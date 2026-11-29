#include <doctest/doctest.h>

#include "khaoz/khaoz_checkpoint.h"

#include <array>
#include <vector>

namespace {

class CheckpointWorld {
  public:
    CheckpointWorld() {
        const khaoz_world_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, {}, 16, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    ~CheckpointWorld() { khaoz_physics_world_destroy(token); }
    CheckpointWorld(const CheckpointWorld&) = delete;
    CheckpointWorld& operator=(const CheckpointWorld&) = delete;

    khaoz_token token{};
};

} // namespace

TEST_SUITE("physics_checkpoint") {
    TEST_CASE("CheckpointRefusesWrongBuildBeforePublishingAWorld") {
        const CheckpointWorld source;
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_checkpoint_read(source.token, nullptr, 0, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(counts.required > 32);
        CHECK(counts.written == 0);
        std::array<uint8_t, 1> sentinel{137};
        CHECK(khaoz_physics_checkpoint_read(source.token, sentinel.data(), 1, &counts) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(sentinel[0] == 137);
        REQUIRE(counts.required > 32);
        std::vector<uint8_t> data(counts.required);
        REQUIRE(khaoz_physics_checkpoint_read(source.token, data.data(), uint32_t(data.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == data.size());

        SUBCASE("same build") {
            khaoz_token output = 0;
            REQUIRE(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) == KHAOZ_OK);
            CHECK(output != source.token);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_NONE);
            CHECK(khaoz_physics_world_destroy(output) == KHAOZ_OK);
        }
        SUBCASE("schema") {
            data[4] = uint8_t(uint32_t(data[4]) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_WRONG_SCHEMA);
            CHECK(output == 0);
        }
        SUBCASE("build") {
            data[8] = uint8_t(uint32_t(data[8]) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_WRONG_BUILD);
            CHECK(output == 0);
        }
        SUBCASE("truncated") {
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size() - 1), &output) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_TRUNCATED);
            CHECK(output == 0);
        }
        SUBCASE("corrupt") {
            data.back() = uint8_t(uint32_t(data.back()) ^ 1u);
            khaoz_token output = source.token;
            CHECK(khaoz_physics_checkpoint_restore(data.data(), uint32_t(data.size()), &output) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(khaoz_physics_checkpoint_failure() == KHAOZ_CHECKPOINT_CORRUPT);
            CHECK(output == 0);
        }
    }
}
