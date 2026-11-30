#include "decoder_codecs.hpp"
#include "mp3_stream.hpp"
#include "pcm_convert.hpp"
#include "wav_chunks.hpp"

// The bundled WAV and MP3 declarations are visible only in the implementation translation unit.
#define MINIAUDIO_IMPLEMENTATION
#include <miniaudio.h>

#include <algorithm>
#include <array>
#include <cstring>
#include <limits>

namespace khaoz::audio {
namespace {

class WavDecoder final : public Decoder {
    std::unique_ptr<AudioSource> file_;
    ma_dr_wav wav_{};
    bool opened_ = false;
    bool invalid_chunk_ = false;
    uint64_t declared_bytes_ = 0;
    uint64_t remaining_frames_ = 0;

    size_t read_bytes(void* destination, size_t bytes) noexcept {
        return invalid_chunk_ || decode_cancelled(cancellation()) ? 0 : file_->read(destination, 1, bytes);
    }

    static size_t read_file(void* source, void* destination, size_t bytes) noexcept {
        return static_cast<WavDecoder*>(source)->read_bytes(destination, bytes);
    }

    static ma_bool32 seek_file(void* source, int offset, ma_dr_wav_seek_origin origin) noexcept {
        auto& decoder = *static_cast<WavDecoder*>(source);
        return !decoder.invalid_chunk_ &&
               decoder.file_->seek(offset, origin == MA_DR_WAV_SEEK_SET ? SeekOrigin::begin : SeekOrigin::current);
    }

    static ma_uint64 inspect_chunk(void* state, ma_dr_wav_read_proc, ma_dr_wav_seek_proc, void*,
                                   const ma_dr_wav_chunk_header* chunk, ma_dr_wav_container container,
                                   const ma_dr_wav_fmt*) noexcept {
        auto& decoder = *static_cast<WavDecoder*>(state);
        if (container == ma_dr_wav_container_riff) {
            decoder.invalid_chunk_ |= chunk->sizeInBytes > static_cast<uint64_t>(std::numeric_limits<int32_t>::max());
            if (std::memcmp(chunk->id.fourcc, "data", 4) == 0) {
                decoder.declared_bytes_ = chunk->sizeInBytes;
            }
        }
        return 0;
    }

  public:
    explicit WavDecoder(std::unique_ptr<AudioSource> file) : file_(std::move(file)) {}

    ~WavDecoder() override {
        if (opened_) {
            ma_dr_wav_uninit(&wav_);
        }
    }

    khaoz_audio_decode_reason_code initialize() {
        opened_ = ma_dr_wav_init_ex(&wav_, read_file, seek_file, nullptr, inspect_chunk, this, this, 0, nullptr);
        if (file_->faulted()) {
            return KHAOZ_AUDIO_DECODE_IO_FAULT;
        }
        if (!opened_ || invalid_chunk_) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        if (wav_.container != ma_dr_wav_container_riff || wav_.translatedFormatTag != MA_DR_WAVE_FORMAT_PCM ||
            wav_.bitsPerSample != 16) {
            return KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT;
        }
        if (!validate_wav_chunks(*file_)) {
            return file_->faulted() ? KHAOZ_AUDIO_DECODE_IO_FAULT : KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        const auto frame_bytes = channels() * sizeof(int16_t);
        if (wav_.fmt.blockAlign != frame_bytes || declared_bytes_ % frame_bytes != 0) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        remaining_frames_ = declared_bytes_ / frame_bytes;
        return KHAOZ_AUDIO_DECODE_NONE;
    }

    uint32_t channels() const noexcept override { return wav_.channels; }
    uint32_t sample_rate() const noexcept override { return wav_.sampleRate; }

    ReadResult read(std::span<int16_t> destination) override {
        const auto capacity = destination.size() / channels();
        const auto requested = std::min<uint64_t>(capacity, remaining_frames_);
        const auto frames = static_cast<uint32_t>(ma_dr_wav_read_pcm_frames_s16(&wav_, requested, destination.data()));
        remaining_frames_ -= frames;
        if (file_->faulted()) {
            return {frames, false, KHAOZ_AUDIO_DECODE_IO_FAULT};
        }
        if (frames < requested) {
            return {frames, false, KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
        }
        return {frames, remaining_frames_ == 0};
    }
};

class Mp3Decoder final : public Decoder {
    Mp3Stream stream_;
    ma_dr_mp3dec codec_{};
    std::array<float, MA_DR_MP3_MAX_SAMPLES_PER_FRAME> pcm_{};
    uint32_t channels_ = 0;
    uint32_t sample_rate_ = 0;
    size_t pcm_frames_ = 0;
    size_t pcm_cursor_ = 0;

    void decode(const Mp3Frame& frame) noexcept {
        if (codec_.header[0] != 0xff) {
            codec_ = {};
        }
        // The exact frame size and cached header keep miniaudio's packet decoder on the validated frame.
        std::ranges::copy(frame.bytes.first<mp3_header_bytes>(), codec_.header);
        codec_.free_format_bytes = static_cast<int>(frame.bytes.size() - frame.header.padding);
        ma_dr_mp3dec_frame_info info{};
        pcm_frames_ = static_cast<size_t>(ma_dr_mp3dec_decode_frame(
            &codec_, frame.bytes.data(), static_cast<int>(frame.bytes.size()), pcm_.data(), &info));
        pcm_cursor_ = 0;
    }

  public:
    explicit Mp3Decoder(std::unique_ptr<AudioSource> file) : stream_(std::move(file)) {}

    khaoz_audio_decode_reason_code initialize() {
        auto frame = stream_.first_frame();
        if (!frame.bytes.empty() && is_mp3_metadata_frame(frame)) {
            frame = stream_.next_frame();
        }
        while (!frame.bytes.empty()) {
            decode(frame);
            if (pcm_frames_ != 0) {
                channels_ = frame.header.channels;
                sample_rate_ = frame.header.sample_rate;
                return KHAOZ_AUDIO_DECODE_NONE;
            }
            frame = stream_.next_frame();
        }
        return frame.reason == KHAOZ_AUDIO_DECODE_NONE ? KHAOZ_AUDIO_DECODE_MALFORMED_DATA : frame.reason;
    }

    uint32_t channels() const noexcept override { return channels_; }
    uint32_t sample_rate() const noexcept override { return sample_rate_; }

    ReadResult read(std::span<int16_t> destination) override {
        const auto capacity = destination.size() / channels();
        uint32_t written = 0;
        while (written < capacity && !decode_cancelled(cancellation())) {
            if (pcm_cursor_ == pcm_frames_) {
                const auto frame = stream_.next_frame(cancellation());
                if (frame.reason != KHAOZ_AUDIO_DECODE_NONE) {
                    return {written, false, frame.reason};
                }
                if (frame.bytes.empty()) {
                    return {written, true};
                }
                if (frame.header.channels != channels()) {
                    return {written, false, KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT};
                }
                decode(frame);
                continue;
            }

            const auto frames = std::min(capacity - written, pcm_frames_ - pcm_cursor_);
            const auto count = frames * channels();
            auto output = destination.subspan(static_cast<size_t>(written) * channels(), count);
            std::ranges::transform(std::span(pcm_).subspan(pcm_cursor_ * channels(), count), output.begin(), to_pcm);
            pcm_cursor_ += frames;
            written += static_cast<uint32_t>(frames);
        }
        return {written, decode_cancelled(cancellation())};
    }
};

template <typename T> OpenResult open_miniaudio(std::unique_ptr<AudioSource> file) {
    auto decoder = std::make_unique<T>(std::move(file));
    const auto reason = decoder->initialize();
    return {reason == KHAOZ_AUDIO_DECODE_NONE ? std::move(decoder) : nullptr, reason};
}

} // namespace

std::optional<Mp3FrameHeader> parse_mp3_header(std::span<const uint8_t, mp3_header_bytes> bytes) noexcept {
    static_assert(mp3_header_bytes == MA_DR_MP3_HDR_SIZE);
    static_assert(mp3_max_frame_bytes == MA_DR_MP3_MAX_FREE_FORMAT_FRAME_SIZE + 1);
    const auto* header = bytes.data();
    if (!ma_dr_mp3_hdr_valid(header) || MA_DR_MP3_HDR_GET_LAYER(header) != 1) {
        return std::nullopt;
    }

    const bool mono = MA_DR_MP3_HDR_IS_MONO(header);
    const bool mpeg1 = MA_DR_MP3_HDR_TEST_MPEG1(header);
    const size_t side_info = mpeg1 ? (mono ? 17 : 32) : (mono ? 9 : 17);
    return Mp3FrameHeader{
        .version_layer = static_cast<uint8_t>(static_cast<unsigned>(bytes[1]) & 0x1eu),
        .sample_rate = ma_dr_mp3_hdr_sample_rate_hz(header),
        .channels = mono ? 1u : 2u,
        .side_info_bytes = side_info,
        .unpadded_bytes = static_cast<size_t>(ma_dr_mp3_hdr_frame_bytes(header, 0)),
        .padding = static_cast<size_t>(ma_dr_mp3_hdr_padding(header)),
    };
}

OpenResult open_wav(std::unique_ptr<AudioSource> file) { return open_miniaudio<WavDecoder>(std::move(file)); }

OpenResult open_mp3(std::unique_ptr<AudioSource> file) { return open_miniaudio<Mp3Decoder>(std::move(file)); }

} // namespace khaoz::audio
