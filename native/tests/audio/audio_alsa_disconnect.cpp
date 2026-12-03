#include <doctest/doctest.h>

#include "audio/mixer.hpp"
#include "audio/output_follower.hpp"

#include <array>
#include <memory>
#include <utility>

namespace {

using namespace khaoz::audio;

using ma_result = int;
using ma_uint64 = uint64_t;
using ma_snd_pcm_state_t = int;
constexpr ma_result MA_SUCCESS = 0;
constexpr ma_result MA_DEVICE_NOT_STARTED = -1;
constexpr ma_result MA_UNAVAILABLE = -22;
constexpr int MA_LOG_LEVEL_DEBUG = 0;
constexpr int MA_LOG_LEVEL_WARNING = 1;
constexpr int MA_LOG_LEVEL_ERROR = 2;
constexpr int MA_SND_PCM_STATE_XRUN = 4;
constexpr int MA_SND_PCM_STATE_DISCONNECTED = 8;
constexpr short POLLIN = 1;
constexpr short POLLOUT = 4;
constexpr unsigned POLLERR = 8;
constexpr unsigned POLLNVAL = 32;

struct pollfd {
    int fd = 0;
    short revents = 0;
    short next = 0;
};

struct ma_snd_pcm_t {
    ma_snd_pcm_state_t state = 0;
};

using ma_snd_pcm_poll_descriptors_revents_proc = int (*)(ma_snd_pcm_t*, pollfd*, int, unsigned short*) noexcept;
using ma_snd_pcm_state_proc = ma_snd_pcm_state_t (*)(ma_snd_pcm_t*) noexcept;

struct Context {
    struct {
        ma_snd_pcm_poll_descriptors_revents_proc snd_pcm_poll_descriptors_revents =
            [](ma_snd_pcm_t*, pollfd* descriptors, int, unsigned short* events) noexcept {
                *events = static_cast<unsigned short>(descriptors[0].revents);
                return 0;
            };
        ma_snd_pcm_state_proc snd_pcm_state = [](ma_snd_pcm_t* pcm) noexcept { return pcm->state; };
    } alsa;
};

struct ma_device {
    Context* pContext;
};

int poll(pollfd* descriptors, int, int) noexcept {
    descriptors[1].revents = std::exchange(descriptors[1].next, POLLOUT);
    return 1;
}

int read(int, ma_uint64*, size_t) noexcept { return -1; }
ma_result ma_result_from_errno(int error) noexcept { return -error; }
void* ma_device_get_log(ma_device*) noexcept { return nullptr; }
void ma_log_post(void*, int, const char*) noexcept {}
void ma_log_postf(void*, int, const char*, ...) noexcept {}

#include <alsa_wait_test.inc>

class AlsaOutput final : public OutputDevice {
    Context context_;
    ma_device device_{&context_};
    ma_snd_pcm_t pcm_;
    bool started_ = false;

  public:
    void report_pcm_state(ma_snd_pcm_state_t state) noexcept { pcm_.state = state; }

    khaoz_audio_device_backend open(OutputSink&) noexcept override {
        started_ = true;
        return KHAOZ_AUDIO_DEVICE_ALSA;
    }

    bool changed() noexcept override {
        if (started_) {
            std::array<pollfd, 2> descriptors{{{}, {.next = static_cast<short>(POLLERR | POLLNVAL)}}};
            const auto result = ma_device_wait__alsa(&device_, &pcm_, descriptors.data(),
                                                     static_cast<int>(descriptors.size()), POLLOUT);
            started_ = result == MA_SUCCESS;
        }
        return !started_;
    }

    void quiesce() noexcept override {}
    void close() noexcept override { started_ = false; }
};

TEST_CASE("ALSA disconnect exits the vendor wait and replaces the started output" *
          doctest::test_suite("audio-output")) {
    Mixer mixer(WorkerMode::manual);
    auto output = std::make_unique<AlsaOutput>();
    auto& alsa = *output;
    OutputFollower follower(mixer, std::move(output));
    follower.poll();
    const auto initial = follower.status();
    REQUIRE(initial.backend == KHAOZ_AUDIO_DEVICE_ALSA);

    alsa.report_pcm_state(MA_SND_PCM_STATE_XRUN);
    follower.poll();
    CHECK(follower.status().generation == initial.generation);

    alsa.report_pcm_state(MA_SND_PCM_STATE_DISCONNECTED);
    follower.poll();
    CHECK(follower.status().backend == KHAOZ_AUDIO_DEVICE_ALSA);
    CHECK(follower.status().generation == initial.generation + 1);
}

} // namespace
