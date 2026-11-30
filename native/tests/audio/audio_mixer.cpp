#include <doctest/doctest.h>

#include "audio/audio_file.hpp"
#include "audio/mixer.hpp"
#include "modeled_output.hpp"

#include <algorithm>
#include <array>
#include <condition_variable>
#include <cstring>
#include <fstream>
#include <functional>
#include <iterator>
#include <mutex>
#include <vector>

namespace {

using namespace khaoz::audio;

constexpr size_t block_frames = KHAOZ_AUDIO_MIX_BLOCK_FRAMES;
using OutputBlock = std::array<float, block_frames * KHAOZ_AUDIO_MIX_CHANNELS>;

enum class Channels : uint8_t { mono = 1, stereo = 2 };

class TestPcm final : public Decoder {
    uint32_t channels_;
    uint32_t remaining_;
    khaoz_audio_decode_reason_code terminal_;

  public:
    TestPcm(Channels channels, uint32_t frames, khaoz_audio_decode_reason_code terminal)
        : channels_(static_cast<uint32_t>(channels)), remaining_(frames), terminal_(terminal) {}

    uint32_t channels() const noexcept override { return channels_; }
    uint32_t sample_rate() const noexcept override { return 48000; }

    ReadResult read(std::span<int16_t> destination) override {
        const auto count = std::min(remaining_, static_cast<uint32_t>(destination.size() / channels_));
        for (size_t i = 0; i < count; ++i) {
            destination[i * channels_] = 8192;
            if (channels_ == 2) {
                destination[i * channels_ + 1] = -16384;
            }
        }
        remaining_ -= count;
        const auto reason = remaining_ == 0 ? terminal_ : KHAOZ_AUDIO_DECODE_NONE;
        return {count, remaining_ == 0 && reason == KHAOZ_AUDIO_DECODE_NONE, reason};
    }
};

class RampPcm final : public Decoder {
    uint32_t position_ = 0;

  public:
    uint32_t channels() const noexcept override { return 1; }
    uint32_t sample_rate() const noexcept override { return 24000; }

    ReadResult read(std::span<int16_t> destination) override {
        const auto count = std::min(uint32_t{257} - position_, static_cast<uint32_t>(destination.size()));
        for (auto& sample : destination.first(count)) {
            sample = static_cast<int16_t>(64 * position_);
            ++position_;
        }
        return {count, position_ == 257};
    }
};

OpenResult pcm(uint32_t frames = 2048, Channels channels = Channels::stereo,
               khaoz_audio_decode_reason_code terminal = KHAOZ_AUDIO_DECODE_NONE) {
    return {std::make_unique<TestPcm>(channels, frames, terminal)};
}

khaoz_audio_clip load(Mixer& mixer, Channels channels = Channels::stereo) {
    khaoz_audio_clip_result result{};
    REQUIRE(mixer.clip_load(pcm(2048, channels), result) == KHAOZ_OK);
    REQUIRE(result.clip != 0);
    return result.clip;
}

khaoz_audio_play_desc play_desc(khaoz_audio_clip clip) {
    khaoz_audio_play_desc desc{};
    desc.clip = clip;
    desc.gain = 1;
    desc.pitch = 1;
    desc.priority = KHAOZ_AUDIO_PRIORITY_NORMAL;
    return desc;
}

khaoz_audio_playback play(Mixer& mixer, const khaoz_audio_play_desc& desc, bool loop = false) {
    khaoz_audio_playback playback = 0;
    REQUIRE(mixer.play(desc, loop, playback) == KHAOZ_OK);
    REQUIRE(playback != 0);
    return playback;
}

khaoz_status active(Mixer& mixer, khaoz_audio_playback playback) {
    khaoz_audio_reason reason{};
    return mixer.voice_update(playback, {}, reason);
}

khaoz_audio_status status(Mixer& mixer, const khaoz_audio_update_desc& desc = {}) {
    khaoz_audio_status result{};
    REQUIRE(mixer.update(desc, result) == KHAOZ_OK);
    return result;
}

OutputBlock render(Mixer& mixer) {
    REQUIRE(mixer.step_mix());
    OutputBlock result{};
    mixer.consume(result);
    return result;
}

TEST_CASE("A default output loss retains queued samples and admits controls until replacement" *
          doctest::test_suite("audio-output")) {
    Mixer mixer(WorkerMode::manual);
    auto modeled = std::make_unique<tests::ModeledOutput>();
    auto& device = *modeled;
    OutputFollower follower(mixer, std::move(modeled));
    follower.poll();
    auto before = status(mixer);
    follower.report(before);
    REQUIRE(before.device_available == 1);
    CHECK(before.device_backend == KHAOZ_AUDIO_DEVICE_CORE_AUDIO);

    khaoz_audio_asset_result asset{};
    REQUIRE(mixer.music_start(OpenResult{std::make_unique<RampPcm>()}, 1, asset) == KHAOZ_OK);
    REQUIRE(mixer.step_decode());
    auto desc = play_desc(load(mixer));
    desc.gain = 0.25F;
    const auto loop = play(mixer, desc, true);
    REQUIRE(mixer.step_mix());
    REQUIRE(mixer.step_mix());
    std::array<float, 2> frame{};
    device.consume(frame);
    CHECK(frame[0] == 0.0625F);
    CHECK(frame[1] == -0.125F);

    device.requested = KHAOZ_AUDIO_DEVICE_UNAVAILABLE;
    follower.poll();
    auto lost = status(mixer);
    follower.report(lost);
    CHECK(lost.device_available == 0);
    CHECK(lost.device_backend == KHAOZ_AUDIO_DEVICE_UNAVAILABLE);
    device.consume(frame);
    CHECK(frame[0] == 0);
    CHECK(status(mixer).sink_frames == 1);
    khaoz_audio_voice_desc gain{};
    gain.flags = KHAOZ_AUDIO_VOICE_GAIN;
    gain.gain = 0.5F;
    khaoz_audio_reason reason{};
    REQUIRE(mixer.voice_update(loop, gain, reason) == KHAOZ_OK);
    khaoz_audio_update_desc pause{};
    pause.flags = KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE | KHAOZ_AUDIO_UPDATE_MUSIC_GAIN;
    pause.music_paused = 1;
    pause.music_gain = 0.5F;
    CHECK(status(mixer, pause).music_state == KHAOZ_AUDIO_MUSIC_PAUSED);

    device.requested = KHAOZ_AUDIO_DEVICE_PULSE_AUDIO;
    follower.poll();
    auto recovered = status(mixer);
    follower.report(recovered);
    CHECK(recovered.device_available == 1);
    CHECK(recovered.device_backend == KHAOZ_AUDIO_DEVICE_PULSE_AUDIO);
    CHECK(recovered.active_loops == 1);
    CHECK(recovered.music_state == KHAOZ_AUDIO_MUSIC_PAUSED);
    CHECK(active(mixer, loop) == KHAOZ_OK);
    device.consume(frame);
    CHECK(frame[0] == 0.0625F + 1.0F / 1024);
    CHECK(frame[1] == -0.125F + 1.0F / 1024);
    std::array<float, (2 * block_frames - 2) * 2> rest{};
    device.consume(rest);
    REQUIRE(mixer.step_mix());
    device.consume(frame);
    CHECK(frame[0] == 0.125F);
    CHECK(frame[1] == -0.25F);
    std::array<float, (block_frames - 1) * 2> paused_tail{};
    device.consume(paused_tail);
    pause.flags = KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE;
    pause.music_paused = 0;
    CHECK(status(mixer, pause).music_state == KHAOZ_AUDIO_MUSIC_PLAYING);
    REQUIRE(mixer.step_mix());
    device.consume(frame);
    CHECK(frame[0] == 0.375F);
    CHECK(frame[1] == 0);
    CHECK(device.closed_before_open);
}

TEST_CASE("A capture endpoint preceding the default playback endpoint is skipped" *
          doctest::test_suite("audio-output")) {
    struct Endpoint {
        bool playback;
        bool is_default;
        int id;
    };
    const std::array endpoints{Endpoint{true, false, 1}, Endpoint{false, true, 2}, Endpoint{true, true, 3}};
    std::optional<int> selected;
    for (const auto& endpoint : endpoints) {
        if (!continue_playback_search(endpoint.playback, endpoint.is_default, endpoint.id, selected))
            break;
    }
    CHECK(selected == 3);
}

TEST_CASE("An ALSA default route change reopens a still-running output" * doctest::test_suite("audio-output")) {
    Mixer mixer(WorkerMode::manual);
    auto modeled = std::make_unique<tests::ModeledOutput>();
    auto& device = *modeled;
    device.requested = KHAOZ_AUDIO_DEVICE_ALSA;
    device.alsa_route = "pcm.default: speakers";
    OutputFollower follower(mixer, std::move(modeled));
    follower.poll();
    auto before = status(mixer);
    follower.report(before);
    REQUIRE(before.device_backend == KHAOZ_AUDIO_DEVICE_ALSA);
    REQUIRE(device.opened_route() == "pcm.default: speakers");
    device.alsa_route = "pcm.default: headset";
    follower.poll();
    CHECK(follower.status().backend == KHAOZ_AUDIO_DEVICE_ALSA);
    CHECK(device.opened_route() == "pcm.default: headset");
    CHECK(device.closed_before_open);
}

TEST_CASE("A rejected output candidate leaves the next mixed frame queued" * doctest::test_suite("audio-output")) {
    Mixer mixer(WorkerMode::manual);
    auto modeled = std::make_unique<tests::ModeledOutput>();
    auto& device = *modeled;
    OutputFollower follower(mixer, std::move(modeled));
    follower.poll();
    const auto loop = play(mixer, play_desc(load(mixer)), true);
    khaoz_audio_asset_result asset{};
    REQUIRE(mixer.music_start(OpenResult{std::make_unique<RampPcm>()}, 1, asset) == KHAOZ_OK);
    REQUIRE(mixer.step_mix());
    std::array<float, 2> frame{};
    device.consume(frame);
    CHECK(frame[0] == 0.25F);
    const auto before = follower.status().generation;
    device.requested = KHAOZ_AUDIO_DEVICE_PULSE_AUDIO;
    device.fail_next_start = true;
    follower.poll();
    CHECK(device.rejected_prefill[0] == 0.0F);
    CHECK(device.rejected_prefill[1] == 0.0F);
    CHECK(status(mixer).sink_frames == 1);
    CHECK(status(mixer).sink_silence_frames == 0);
    CHECK(follower.status().generation == before);
    follower.poll();
    CHECK(follower.status().generation == before + 1);
    device.consume(frame);
    CHECK(frame[0] == 0.25F + 1.0F / 1024);
    CHECK(frame[1] == -0.5F + 1.0F / 1024);
    CHECK(status(mixer).sink_frames == 2);
    CHECK(active(mixer, loop) == KHAOZ_OK);
}

TEST_CASE("Saturated one-shots steal lowest priority in rotating order" * doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    auto desc = play_desc(load(mixer));
    std::array<khaoz_audio_playback, 16> played{};
    for (size_t i = 0; i < played.size(); ++i) {
        desc.priority = i == 2 || i == 5 ? KHAOZ_AUDIO_PRIORITY_LOW : KHAOZ_AUDIO_PRIORITY_HIGH;
        played[i] = play(mixer, desc);
    }
    desc.priority = KHAOZ_AUDIO_PRIORITY_LOW;
    const auto replacement = play(mixer, desc);
    CHECK(active(mixer, played[2]) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(active(mixer, played[5]) == KHAOZ_OK);
    const auto second = play(mixer, desc);
    CHECK(active(mixer, played[5]) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(active(mixer, replacement) == KHAOZ_OK);
    CHECK(active(mixer, second) == KHAOZ_OK);
    CHECK(active(mixer, played[0]) == KHAOZ_OK);
    CHECK(status(mixer).active_one_shots == played.size());
}

TEST_CASE("Protected loop saturation leaves active identities untouched" * doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    const auto desc = play_desc(load(mixer));
    std::array<khaoz_audio_playback, 4> loops{};
    for (auto& token : loops) {
        token = play(mixer, desc, true);
    }
    khaoz_audio_playback refused = 0;
    CHECK(mixer.play(desc, true, refused) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(refused == 0);
    for (size_t i = 0; i < 17; ++i) {
        play(mixer, desc);
    }
    for (const auto token : loops) {
        CHECK(active(mixer, token) == KHAOZ_OK);
    }
    khaoz_audio_reason reason{};
    REQUIRE(mixer.loop_stop(loops.front(), reason) == KHAOZ_OK);
    CHECK(play(mixer, desc, true) != loops.front());
    CHECK(active(mixer, loops.front()) == KHAOZ_ERROR_STALE_HANDLE);
}

TEST_CASE("A detach refusal keeps clip and loops live with a quiesced sink" * doctest::test_suite("audio-mixer")) {
    khaoz_audio_playback blocked = 0;
    Mixer mixer(
        WorkerMode::manual,
        [](khaoz_audio_playback token, void* context) noexcept {
            return token != *static_cast<const khaoz_audio_playback*>(context);
        },
        &blocked);
    const auto clip = load(mixer);
    auto desc = play_desc(clip);
    desc.gain = 0.25F;
    const auto first = play(mixer, desc, true);
    blocked = play(mixer, desc, true);
    const auto second = blocked;
    constexpr size_t ring_blocks = 4;
    for (size_t block = 0; block < ring_blocks; ++block) {
        REQUIRE(mixer.step_mix());
    }
    REQUIRE_FALSE(mixer.step_mix());

    khaoz_audio_reason reason{};
    CHECK(mixer.loop_stop(second, reason) == KHAOZ_ERROR_FAULTED);
    CHECK(reason == KHAOZ_AUDIO_REASON_DETACH);
    CHECK(mixer.clip_unload(clip, reason) == KHAOZ_ERROR_FAULTED);
    CHECK(reason == KHAOZ_AUDIO_REASON_DETACH);
    CHECK(active(mixer, first) == KHAOZ_OK);
    CHECK(active(mixer, second) == KHAOZ_OK);
    const auto one_shot = play(mixer, desc);
    blocked = 0;
    REQUIRE(mixer.loop_stop(second, reason) == KHAOZ_OK);
    REQUIRE(mixer.clip_unload(clip, reason) == KHAOZ_OK);
    CHECK(active(mixer, first) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(active(mixer, second) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(active(mixer, one_shot) == KHAOZ_ERROR_STALE_HANDLE);
    khaoz_audio_playback stale = 0;
    CHECK(mixer.play(desc, true, stale) == KHAOZ_ERROR_STALE_HANDLE);

    std::array<float, ring_blocks * std::tuple_size_v<OutputBlock>> queued{};
    mixer.consume(queued);
    CHECK(queued.front() == doctest::Approx(0.125F));
    CHECK(render(mixer).front() == 0);
}

TEST_CASE("Effective bus gain affects newly mixed PCM for the same loop" * doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    auto desc = play_desc(load(mixer));
    desc.gain = 0.125F;
    const auto token = play(mixer, desc, true);
    CHECK(render(mixer).front() == doctest::Approx(0.03125F));
    khaoz_audio_voice_desc change{};
    change.flags = KHAOZ_AUDIO_VOICE_GAIN;
    change.gain = 0.025F;
    khaoz_audio_reason reason{};
    REQUIRE(mixer.voice_update(token, change, reason) == KHAOZ_OK);
    CHECK(render(mixer).front() == doctest::Approx(0.00625F));
    CHECK(active(mixer, token) == KHAOZ_OK);
}

TEST_CASE("Only mono SFX spatialize with the listener and captured inverse-distance curve" *
          doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    auto desc = play_desc(load(mixer));
    desc.positional = 1;
    desc.position = {-8, 0, 0};
    desc.attenuation = {1, 1, 50};
    const auto stereo = play(mixer, desc, true);
    const auto stereo_pcm = render(mixer);
    CHECK(stereo_pcm[0] == doctest::Approx(0.25F));
    CHECK(stereo_pcm[1] == doctest::Approx(-0.5F));
    khaoz_audio_reason reason{};
    REQUIRE(mixer.loop_stop(stereo, reason) == KHAOZ_OK);

    desc.clip = load(mixer, Channels::mono);
    desc.attenuation = {2, 0.5F, 6};
    play(mixer, desc, true);
    const auto mono_pcm = render(mixer);
    CHECK(mono_pcm[0] == doctest::Approx(0.125F));
    CHECK(mono_pcm[1] == doctest::Approx(0));
    khaoz_audio_update_desc update{};
    update.flags = KHAOZ_AUDIO_UPDATE_LISTENER;
    update.listener = {{}, {0, 0, 1}, {0, 1, 0}};
    status(mixer, update);
    const auto rotated = render(mixer);
    CHECK(rotated[0] == doctest::Approx(0));
    CHECK(rotated[1] == doctest::Approx(0.125F));
}

struct SpeakerCapture {
    khaoz_audio_vec3 position;
    float left;
    float right;
};

TEST_CASE("Mono SFX match the pinned OpenAL Soft stereo speaker captures" * doctest::test_suite("audio-mixer")) {
    constexpr std::array captures{
        SpeakerCapture{{0, 0, -8}, 0.074457765F, 0.074457765F},
        SpeakerCapture{{2.070552361F, 0, -7.727406610F}, 0.049629822F, 0.097465247F},
        SpeakerCapture{{4, 0, -6.928203230F}, 0.026761247F, 0.115149587F},
        SpeakerCapture{{5.656854249F, 0, -5.656854249F}, 0.009333571F, 0.124818511F},
        SpeakerCapture{{6.928203230F, 0, -4}, 0, 0.125F},
        SpeakerCapture{{8, 0, 0}, 0, 0.125F},
        SpeakerCapture{{-8, 0, 0}, 0.125F, 0},
        SpeakerCapture{{7.727406610F, 0, 2.070552361F}, -0.000965258F, 0.119775467F},
        SpeakerCapture{{5.656854249F, 0, 5.656854249F}, 0.009850411F, 0.098238751F},
        SpeakerCapture{{-5.656854249F, 0, 5.656854249F}, 0.098238751F, 0.009850411F},
        SpeakerCapture{{0, 0, 8}, 0.050542232F, 0.050542232F},
        SpeakerCapture{{0, 8, 0}, 0.0625F, 0.0625F},
        SpeakerCapture{{0, 6.8F, 0}, 0.062495872F, 0.062495872F},
        SpeakerCapture{{4, 4, -4}, 0.019089794F, 0.113382846F},
        SpeakerCapture{{-0.0011077302F, 8.0F, -0.0008499913F}, 0.0625F, 0.0625F},
        SpeakerCapture{{-0.0011077302F, -8.0F, -0.0008499913F}, 0.0625F, 0.0625F},
        SpeakerCapture{{-0.011077297F, 7.999987815F, -0.008499909F}, 0.062607631F, 0.062400263F},
        SpeakerCapture{{0, 0, -1}, 0.148915529F, 0.148915529F},
        SpeakerCapture{{0, 0, -4}, 0.099277027F, 0.099277027F},
        SpeakerCapture{{0, 0, -6}, 0.074457765F, 0.074457765F},
    };
    Mixer mixer(WorkerMode::manual);
    auto desc = play_desc(load(mixer, Channels::mono));
    desc.positional = 1;
    desc.attenuation = {2, 0.5F, 6};
    khaoz_audio_reason reason{};
    for (const auto& capture : captures) {
        CAPTURE(capture.position.x);
        CAPTURE(capture.position.y);
        CAPTURE(capture.position.z);
        desc.position = capture.position;
        const auto voice = play(mixer, desc, true);
        const auto output = render(mixer);
        CHECK(output[0] == doctest::Approx(capture.left).epsilon(0.000001));
        CHECK(output[1] == doctest::Approx(capture.right).epsilon(0.000001));
        REQUIRE(mixer.loop_stop(voice, reason) == KHAOZ_OK);
    }
    desc.positional = 0;
    play(mixer, desc, true);
    const auto relative = render(mixer);
    CHECK(relative[0] == doctest::Approx(0.148915529F).epsilon(0.000001));
    CHECK(relative[1] == doctest::Approx(0.148915529F).epsilon(0.000001));
}

class FaultyPrime final : public Decoder {
    Mixer& mixer_;
    khaoz_audio_music_state& observed_;

  public:
    FaultyPrime(Mixer& mixer, khaoz_audio_music_state& observed) : mixer_(mixer), observed_(observed) {}

    uint32_t channels() const noexcept override { return 2; }
    uint32_t sample_rate() const noexcept override { return 48000; }

    ReadResult read(std::span<int16_t>) override {
        khaoz_audio_status snapshot{};
        if (mixer_.update({}, snapshot) == KHAOZ_OK) {
            observed_ = snapshot.music_state;
        }
        return {.reason = KHAOZ_AUDIO_DECODE_IO_FAULT};
    }
};

TEST_CASE("A failed music replacement stops the incumbent before returning its refusal" *
          doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    khaoz_audio_asset_result result{};
    REQUIRE(mixer.music_start(pcm(), 0.5F, result) == KHAOZ_OK);
    CHECK(render(mixer).front() == doctest::Approx(0.125F));

    SUBCASE("missing asset") {
        CHECK(mixer.music_start(OpenResult{nullptr, KHAOZ_AUDIO_DECODE_MISSING_FILE}, 1, result) ==
              KHAOZ_ERROR_FAULTED);
        CHECK(result.decode_reason == KHAOZ_AUDIO_DECODE_MISSING_FILE);
    }
    SUBCASE("empty asset") {
        CHECK(mixer.music_start(pcm(0), 1, result) == KHAOZ_ERROR_FAULTED);
        CHECK(result.reason == KHAOZ_AUDIO_REASON_EMPTY_ASSET);
    }
    SUBCASE("faulty prime") {
        khaoz_audio_music_state observed = KHAOZ_AUDIO_MUSIC_PLAYING;
        OpenResult faulty{std::make_unique<FaultyPrime>(mixer, observed)};
        CHECK(mixer.music_start(std::move(faulty), 1, result) == KHAOZ_ERROR_FAULTED);
        CHECK(result.decode_reason == KHAOZ_AUDIO_DECODE_IO_FAULT);
        CHECK(observed == KHAOZ_AUDIO_MUSIC_STOPPED);
    }

    CHECK(status(mixer).music_state == KHAOZ_AUDIO_MUSIC_STOPPED);
    CHECK(render(mixer).front() == 0);
}

struct ReadObservation {
    bool reached_damage = false;
    bool read_past_damage = false;
    bool released = false;
};

class DamagedMp3Source final : public AudioSource {
    static constexpr size_t suffix_bytes = size_t{128} * 1024;
    ReadObservation& observation_;
    std::vector<char> prefix_;
    std::function<void()> on_damage_;
    size_t offset_ = 0;
    bool faulted_ = false;

  public:
    DamagedMp3Source(ReadObservation& observation, std::vector<char> prefix, std::function<void()> on_damage)
        : observation_(observation), prefix_(std::move(prefix)), on_damage_(std::move(on_damage)) {}

    ~DamagedMp3Source() override { observation_.released = true; }

    size_t read(void* destination, size_t size, size_t count) noexcept override {
        const auto length = prefix_.size() + suffix_bytes;
        const auto items = size == 0 ? 0 : std::min(count, (length - offset_) / size);
        const auto bytes = items * size;
        if (faulted_ || bytes == 0) {
            return 0;
        }
        std::memset(destination, 0, bytes);
        const auto start = offset_;
        offset_ += bytes;
        if (start < prefix_.size()) {
            std::memcpy(destination, prefix_.data() + start, std::min(bytes, prefix_.size() - start));
        } else if (observation_.reached_damage) {
            observation_.read_past_damage = true;
        } else {
            observation_.reached_damage = true;
            try {
                on_damage_();
            } catch (...) {
                faulted_ = true;
                return 0;
            }
        }
        return items;
    }

    bool seek(int64_t, SeekOrigin) noexcept override { return false; }
    int64_t tell() noexcept override { return static_cast<int64_t>(offset_); }
    bool faulted() const noexcept override { return faulted_; }
};

TEST_CASE("Superseding an MP3 during resync abandons the damaged suffix" * doctest::test_suite("audio-mixer")) {
    ReadObservation observation;
    Mixer mixer(WorkerMode::manual);
    std::ifstream file("fixtures/mono.mp3", std::ios::binary);
    REQUIRE(file.is_open());
    std::vector<char> prefix{std::istreambuf_iterator<char>{file}, {}};
    REQUIRE_FALSE(prefix.empty());

    khaoz_status replacement = KHAOZ_ERROR_INTERNAL;
    auto opened = open_decoder("damaged.mp3", std::make_unique<DamagedMp3Source>(observation, std::move(prefix), [&] {
                                   khaoz_audio_asset_result result{};
                                   replacement = mixer.music_start(pcm(), 0.5F, result);
                               }));
    khaoz_audio_asset_result result{};
    REQUIRE(mixer.music_start(std::move(opened), 1, result) == KHAOZ_OK);

    for (size_t block = 0; !observation.reached_damage && block < 64; ++block) {
        mixer.step_decode();
        if (!observation.reached_damage) {
            render(mixer);
        }
    }
    REQUIRE(observation.reached_damage);
    CHECK_FALSE(observation.read_past_damage);
    CHECK(observation.released);
    REQUIRE(replacement == KHAOZ_OK);
    REQUIRE(mixer.step_decode());
    CHECK(render(mixer).back() == doctest::Approx(-0.25F));
    CHECK(render(mixer).back() == doctest::Approx(-0.25F));
    CHECK(status(mixer).music_state == KHAOZ_AUDIO_MUSIC_PLAYING);
}

class Signal {
    std::mutex mutex_;
    std::condition_variable changed_;
    bool ready_ = false;

  public:
    void set() noexcept {
        const std::lock_guard lock(mutex_);
        ready_ = true;
        changed_.notify_one();
    }

    void wait() {
        std::unique_lock lock(mutex_);
        changed_.wait(lock, [this] { return ready_; });
    }
};

struct BlockedMp3Read {
    ReadObservation observation;
    Signal entered;
    Signal retired;

    OpenResult open() {
        // A silent 24 kHz MPEG-2 frame fits in the music ring before the sink consumes anything.
        constexpr std::array<uint8_t, 4> header{0xff, 0xf3, 0x84, 0xc0};
        std::vector<char> prefix(192);
        std::memcpy(prefix.data(), header.data(), header.size());
        return open_decoder("blocked.mp3", std::make_unique<DamagedMp3Source>(observation, std::move(prefix), [this] {
                                entered.set();
                                retired.wait();
                            }));
    }

    DecodeWake wake() noexcept {
        return {[](void* event) noexcept { static_cast<Signal*>(event)->set(); }, &retired};
    }
};

class ReplacementPcm final : public Decoder {
    Signal& buffered_;
    size_t remaining_ = 2 * block_frames;

  public:
    explicit ReplacementPcm(Signal& buffered) : buffered_(buffered) {}

    uint32_t channels() const noexcept override { return 1; }
    uint32_t sample_rate() const noexcept override { return 48000; }

    ReadResult read(std::span<int16_t> destination) override {
        if (remaining_ == 0) {
            // A worker has already queued the block beyond the synchronous prime before asking for EOF.
            buffered_.set();
            return {.end = true};
        }
        const auto count = std::min(remaining_, destination.size());
        std::ranges::fill(destination.first(count), int16_t{8192});
        remaining_ -= count;
        return {static_cast<uint32_t>(count)};
    }
};

TEST_CASE("Threaded teardown joins an MP3 read released by cancellation" * doctest::test_suite("audio-mixer-worker")) {
    BlockedMp3Read replaced;
    BlockedMp3Read destroyed;
    Signal replacement_buffered;
    auto mixer = std::make_unique<Mixer>(WorkerMode::threaded);
    khaoz_audio_asset_result result{};

    REQUIRE(mixer->music_start(replaced.open(), 1, result, replaced.wake()) == KHAOZ_OK);
    replaced.entered.wait();
    REQUIRE(mixer->music_stop() == KHAOZ_OK);
    OpenResult replacement{std::make_unique<ReplacementPcm>(replacement_buffered)};
    REQUIRE(mixer->music_start(std::move(replacement), 1, result) == KHAOZ_OK);
    replacement_buffered.wait();

    REQUIRE(mixer->music_start(destroyed.open(), 1, result, destroyed.wake()) == KHAOZ_OK);
    destroyed.entered.wait();
    mixer.reset();

    CHECK(replaced.observation.released);
    CHECK_FALSE(replaced.observation.read_past_damage);
    CHECK(destroyed.observation.released);
    CHECK_FALSE(destroyed.observation.read_past_damage);
}

TEST_CASE("Music pause, underrun and normal EOF preserve queued source PCM" * doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    khaoz_audio_asset_result result{};
    REQUIRE(mixer.music_start(pcm(2 * KHAOZ_AUDIO_MIX_BLOCK_FRAMES), 1, result) == KHAOZ_OK);
    khaoz_audio_update_desc update{};
    update.flags = KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE;
    update.music_paused = 1;
    CHECK(status(mixer, update).music_state == KHAOZ_AUDIO_MUSIC_PAUSED);
    CHECK(render(mixer).front() == 0);
    update.music_paused = 0;
    status(mixer, update);
    CHECK(render(mixer).back() == doctest::Approx(-0.5F));
    CHECK(render(mixer).front() == 0);
    const auto underrun = status(mixer);
    CHECK(underrun.music_state == KHAOZ_AUDIO_MUSIC_UNDERRUN);
    CHECK(underrun.music_underrun_frames == block_frames);
    REQUIRE(mixer.step_decode());
    CHECK(render(mixer).back() == doctest::Approx(-0.5F));
    CHECK(status(mixer).music_state == KHAOZ_AUDIO_MUSIC_EOF);
    CHECK_FALSE(mixer.step_decode());
}

TEST_CASE("A late music fault preserves decoded samples before exposing the fault" *
          doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    khaoz_audio_asset_result result{};
    REQUIRE(mixer.music_start(pcm(KHAOZ_AUDIO_MIX_BLOCK_FRAMES + 1, Channels::stereo, KHAOZ_AUDIO_DECODE_IO_FAULT), 1,
                              result) == KHAOZ_OK);
    REQUIRE(mixer.step_decode());
    CHECK(render(mixer).back() == doctest::Approx(-0.5F));
    const auto tail = render(mixer);
    CHECK(tail[0] == doctest::Approx(0.25F));
    CHECK(tail[2] == 0);
    const auto fault = status(mixer);
    CHECK(fault.music_state == KHAOZ_AUDIO_MUSIC_FAULT);
    CHECK(fault.music_decode_reason == KHAOZ_AUDIO_DECODE_IO_FAULT);
    CHECK(fault.music_underrun_frames == 0);
    REQUIRE(mixer.music_stop() == KHAOZ_OK);
    CHECK(status(mixer).music_state == KHAOZ_AUDIO_MUSIC_STOPPED);
}

TEST_CASE("Music resampling keeps its fractional position across decode blocks" * doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    khaoz_audio_asset_result result{};
    REQUIRE(mixer.music_start(OpenResult{std::make_unique<RampPcm>()}, 1, result) == KHAOZ_OK);
    const auto first = render(mixer);
    CHECK(first[0] == 0);
    CHECK(first[2] == doctest::Approx(0.0009765625F));
    REQUIRE(mixer.step_decode());
    const auto second = render(mixer);
    CHECK(second[0] == doctest::Approx(0.25F));
    CHECK(second.back() == doctest::Approx(0.4990234375F));
    const auto last = render(mixer);
    CHECK(last[0] == doctest::Approx(0.5F));
    CHECK(last[2] == doctest::Approx(0.5F));
    CHECK(last[4] == 0);
    CHECK(status(mixer).music_state == KHAOZ_AUDIO_MUSIC_EOF);
}

TEST_CASE("Modeled consumption preserves block order and reports zero-filled frames" *
          doctest::test_suite("audio-mixer")) {
    Mixer mixer(WorkerMode::manual);
    auto desc = play_desc(load(mixer));
    const auto token = play(mixer, desc, true);
    REQUIRE(mixer.step_mix());
    khaoz_audio_voice_desc change{};
    change.flags = KHAOZ_AUDIO_VOICE_GAIN;
    change.gain = 0.5F;
    khaoz_audio_reason reason{};
    REQUIRE(mixer.voice_update(token, change, reason) == KHAOZ_OK);
    REQUIRE(mixer.step_mix());
    std::array<float, 3 * std::tuple_size_v<OutputBlock>> output{};
    mixer.consume(output);
    CHECK(output[0] == doctest::Approx(0.25F));
    CHECK(output[std::tuple_size_v<OutputBlock>] == doctest::Approx(0.125F));
    CHECK(output[2 * std::tuple_size_v<OutputBlock>] == 0);
    const auto counters = status(mixer);
    CHECK(counters.frames_mixed == 2 * block_frames);
    CHECK(counters.sink_frames == 2 * block_frames);
    CHECK(counters.sink_silence_frames == block_frames);

    for (size_t i = 0; i < 4; ++i) {
        change.gain = static_cast<float>(i + 1) / 4.0F;
        REQUIRE(mixer.voice_update(token, change, reason) == KHAOZ_OK);
        REQUIRE(mixer.step_mix());
    }
    CHECK_FALSE(mixer.step_mix());
    std::array<float, 4 * std::tuple_size_v<OutputBlock>> wrapped{};
    mixer.consume(wrapped);
    CHECK(wrapped[0] == doctest::Approx(0.0625F));
    CHECK(wrapped[std::tuple_size_v<OutputBlock>] == doctest::Approx(0.125F));
    CHECK(wrapped[2 * std::tuple_size_v<OutputBlock>] == doctest::Approx(0.1875F));
    CHECK(wrapped[3 * std::tuple_size_v<OutputBlock>] == doctest::Approx(0.25F));
    CHECK(status(mixer).sink_frames == 6 * block_frames);
}

struct Context {
    khaoz_audio_context id{};

    Context() {
        const khaoz_audio_context_desc desc{sizeof(khaoz_audio_context_desc), KHAOZ_AUDIO_MIXER_DESC_VERSION};
        REQUIRE(khaoz_audio_create(&desc, &id) == KHAOZ_OK);
    }
    ~Context() {
        if (id.token != 0) {
            khaoz_audio_destroy(id);
        }
    }
    Context(const Context&) = delete;
    Context& operator=(const Context&) = delete;
};

TEST_CASE("The threaded audio ABI owns tokens and controls without a device" * doctest::test_suite("audio-mixer")) {
    Context owner;
    Context other;
    const khaoz_audio_decoder_desc asset{sizeof(khaoz_audio_decoder_desc), KHAOZ_AUDIO_DECODER_DESC_VERSION,
                                         "fixtures/mono.ogg"};
    khaoz_audio_clip_result clip{};
    REQUIRE(khaoz_audio_clip_load(owner.id, &asset, &clip) == KHAOZ_OK);
    auto desc = play_desc(clip.clip);
    desc.size = sizeof(desc);
    desc.version = KHAOZ_AUDIO_MIXER_DESC_VERSION;
    khaoz_audio_playback loop = 0;
    CHECK(khaoz_audio_loop_start(other.id, &desc, &loop) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(loop == 0);
    REQUIRE(khaoz_audio_loop_start(owner.id, &desc, &loop) == KHAOZ_OK);
    khaoz_audio_reason reason{};
    CHECK(khaoz_audio_loop_stop(other.id, loop, &reason) == KHAOZ_ERROR_STALE_HANDLE);
    const khaoz_audio_voice_desc query{sizeof(khaoz_audio_voice_desc), KHAOZ_AUDIO_MIXER_DESC_VERSION, 0, 0, {}};
    CHECK(khaoz_audio_voice_update(owner.id, loop, &query, &reason) == KHAOZ_OK);

    const khaoz_audio_music_desc track{sizeof(khaoz_audio_music_desc), KHAOZ_AUDIO_MIXER_DESC_VERSION,
                                       "fixtures/stereo.ogg", 0.5F};
    khaoz_audio_asset_result result{};
    REQUIRE(khaoz_audio_music_start(owner.id, &track, &result) == KHAOZ_OK);
    khaoz_audio_status snapshot{};
    const khaoz_audio_update_desc pause{
        sizeof(khaoz_audio_update_desc), KHAOZ_AUDIO_MIXER_DESC_VERSION, KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE, 1, 0, {}};
    REQUIRE(khaoz_audio_update(owner.id, &pause, &snapshot) == KHAOZ_OK);
    CHECK(snapshot.device_available == 0);
    CHECK(snapshot.active_loops == 1);
    CHECK(snapshot.music_state == KHAOZ_AUDIO_MUSIC_PAUSED);
    auto missing = track;
    missing.path_utf8 = "fixtures/missing.ogg";
    CHECK(khaoz_audio_music_start(owner.id, &missing, &result) == KHAOZ_ERROR_FAULTED);
    CHECK(result.decode_reason == KHAOZ_AUDIO_DECODE_MISSING_FILE);
    REQUIRE(khaoz_audio_clip_unload(owner.id, clip.clip, &reason) == KHAOZ_OK);
    CHECK(khaoz_audio_loop_stop(owner.id, loop, &reason) == KHAOZ_ERROR_STALE_HANDLE);
    REQUIRE(khaoz_audio_update(owner.id, nullptr, &snapshot) == KHAOZ_OK);
    CHECK(snapshot.active_loops == 0);
    CHECK(snapshot.music_state == KHAOZ_AUDIO_MUSIC_STOPPED);

    const auto stale = owner.id;
    REQUIRE(khaoz_audio_destroy(stale) == KHAOZ_OK);
    owner.id = {};
    CHECK(khaoz_audio_update(stale, nullptr, &snapshot) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(khaoz_audio_destroy(stale) == KHAOZ_ERROR_STALE_HANDLE);
}

} // namespace
