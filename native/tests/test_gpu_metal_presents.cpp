#include "gpu/metal/window_retirement.hpp"

#include <doctest/doctest.h>

#include <deque>
#include <string_view>
#include <vector>

using namespace khaoz::metal;

namespace {

constexpr khaoz_gpu_handle owner = 7;
constexpr size_t frames_in_flight = 3;

using held_list = std::vector<std::shared_ptr<drawable_release>>;

std::shared_ptr<present_receipt> present(window_retirement& presents) {
    auto receipt = std::make_shared<present_receipt>();
    receipt->writer.completion = std::make_shared<completion_signal>();
    presents.prepare(owner);
    presents.publish(receipt);
    return receipt;
}

void finish(present_receipt& receipt) {
    receipt.writer.completion->signal();
    receipt.buffer_completed.signal();
}

/// Presents frames whose GPU work finishes in order, three frames late, and whose drawables all stay with the system.
held_list run_frames(window_retirement& presents, size_t count) {
    held_list drawables;
    std::deque<std::shared_ptr<present_receipt>> running;
    for (size_t frame = 0; frame < count; ++frame) {
        running.push_back(present(presents));
        drawables.push_back(presents.hold_drawable());
        if (running.size() > frames_in_flight) {
            finish(*running.front());
            running.pop_front();
        }
    }
    for (const auto& receipt : running)
        finish(*receipt);
    return drawables;
}

std::string_view outstanding(const window_retirement& presents) {
    const char* const operation = presents.wait(DISPATCH_TIME_NOW);
    return operation != nullptr ? operation : "";
}

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalPresentsGoOnWhileTheSystemKeepsTheirDrawables") {
        window_retirement presents;
        auto drawables = run_frames(presents, 1000);
        CHECK(outstanding(presents) == "CAMetalDrawable.retirement");
        SUBCASE("they come back late, all at once") {
            for (const auto& drawable : drawables)
                drawable->report();
            CHECK(outstanding(presents).empty());
            drawables = run_frames(presents, 1000);
            CHECK(outstanding(presents) == "CAMetalDrawable.retirement");
            drawables.clear();
            CHECK(outstanding(presents).empty());
        }
        SUBCASE("one never comes back") {
            drawables.resize(1);
            run_frames(presents, 1000).clear();
            CHECK(outstanding(presents) == "CAMetalDrawable.retirement");
        }
    }

    TEST_CASE("MetalPresentsWithUnfinishedGpuWorkStayLimited") {
        window_retirement presents;
        std::vector<std::shared_ptr<present_receipt>> running;
        khaoz_gpu_refusal refusal{};
        while (running.size() < 1000 && refusal.reason == 0) {
            try {
                running.push_back(present(presents));
            } catch (const khaoz::gpu::refusal_error& error) {
                refusal = error.details;
            }
        }
        CHECK(refusal.reason == KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY);
        CHECK(refusal.subject == owner);

        running.front()->writer.completion->signal();
        CHECK_THROWS_AS(present(presents), khaoz::gpu::refusal_error);
        running.front()->buffer_completed.signal();
        CHECK_NOTHROW(present(presents));
        CHECK(outstanding(presents) == "MTLCommandBuffer.renderCompletion");
    }

    TEST_CASE("MetalDrawableCountsOnceHoweverOftenItsReleaseIsReported") {
        window_retirement presents;
        const auto shown = presents.hold_drawable();
        auto dropped = presents.hold_drawable();
        shown->report();
        shown->report();
        CHECK(outstanding(presents) == "CAMetalDrawable.retirement");
        dropped.reset();
        CHECK(outstanding(presents).empty());
    }
}
