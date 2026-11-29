#include "decoder_codecs.hpp"
#include "mp3_stream.hpp"
#include "pcm_convert.hpp"
#include "wav_chunks.hpp"

// The bundled WAV and MP3 declarations are visible only in the implementation translation unit.
#define MINIAUDIO_IMPLEMENTATION
#include <miniaudio.h>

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
        return invalid_chunk_ ? 0 : file_->read(destination, 1, bytes);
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

    khaoz_audio_decode_reason initialize() {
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
    std::unique_ptr<AudioSource> file_;
    Mp3Stream stream_;
    ma_dr_mp3 mp3_{};
    bool opened_ = false;
    static constexpr auto unknown_count = std::numeric_limits<ma_uint64>::max();
    ma_uint64 declared_frames_ = unknown_count;
    ma_uint64 frame_end_ = 0;
    std::array<float, MA_DR_MP3_MAX_SAMPLES_PER_FRAME> pcm_{};

    static size_t read_file(void* source, void* destination, size_t bytes) noexcept {
        return static_cast<Mp3Stream*>(source)->read(destination, bytes);
    }

    static ma_bool32 seek_file(void* source, int offset, ma_dr_mp3_seek_origin origin) noexcept {
        const auto whence = origin == MA_DR_MP3_SEEK_SET   ? SeekOrigin::begin
                            : origin == MA_DR_MP3_SEEK_CUR ? SeekOrigin::current
                                                           : SeekOrigin::end;
        return static_cast<Mp3Stream*>(source)->seek(offset, whence);
    }

    static ma_bool32 tell_file(void* source, ma_int64* cursor) noexcept {
        *cursor = static_cast<Mp3Stream*>(source)->tell();
        return *cursor >= 0;
    }

    bool first_frame_is_vbri() const noexcept {
        if (mp3_.pcmFramesRemainingInMP3Frame == 0) {
            return false;
        }

        const auto* header = mp3_.decoder.header;
        const auto frame_bytes =
            ma_dr_mp3_hdr_frame_bytes(header, mp3_.decoder.free_format_bytes) + ma_dr_mp3_hdr_padding(header);
        if (frame_bytes <= 0 || static_cast<size_t>(frame_bytes) > mp3_.dataConsumed) {
            return false;
        }
        const auto buffered = std::span(mp3_.pData, mp3_.dataConsumed).last(static_cast<size_t>(frame_bytes));
        const auto frame_start = mp3_.streamCursor - mp3_.dataSize - buffered.size();
        return frame_start < mp3_.streamLength && is_vbri_frame(buffered, mp3_.streamLength - frame_start);
    }

    bool open_codec() noexcept {
        return ma_dr_mp3_init(&mp3_, read_file, seek_file, tell_file, nullptr, &stream_, nullptr) != 0;
    }

  public:
    explicit Mp3Decoder(std::unique_ptr<AudioSource> file) : file_(std::move(file)), stream_(*file_) {}

    ~Mp3Decoder() override {
        if (opened_) {
            ma_dr_mp3_uninit(&mp3_);
        }
    }

    khaoz_audio_decode_reason initialize() {
        opened_ = stream_.initialize() && open_codec();
        if (opened_ && !file_->faulted() && first_frame_is_vbri()) {
            const auto metadata_end = mp3_.streamCursor - mp3_.dataSize;
            ma_dr_mp3_uninit(&mp3_);
            stream_.trim_prefix(static_cast<int64_t>(metadata_end));
            opened_ = open_codec();
        }
        if (file_->faulted()) {
            return KHAOZ_AUDIO_DECODE_IO_FAULT;
        }
        if (!opened_) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        // NLayer retains encoder delay and padding in the decoded audio.
        declared_frames_ = mp3_.totalPCMFrameCount;
        mp3_.totalPCMFrameCount = unknown_count;
        mp3_.delayInPCMFrames = 0;
        mp3_.paddingInPCMFrames = 0;
        frame_end_ = mp3_.streamCursor - mp3_.dataSize;
        return KHAOZ_AUDIO_DECODE_NONE;
    }

    uint32_t channels() const noexcept override { return mp3_.channels; }
    uint32_t sample_rate() const noexcept override { return mp3_.sampleRate; }

    ReadResult read(std::span<int16_t> destination) override {
        const auto capacity = destination.size() / channels();
        uint32_t written = 0;
        while (written < capacity) {
            // Check the layout of each MPEG frame before handing its samples to the caller.
            const auto request = std::min<size_t>(capacity - written, std::max(1u, mp3_.pcmFramesRemainingInMP3Frame));
            const auto frames = ma_dr_mp3_read_pcm_frames_f32(&mp3_, request, pcm_.data());
            if (file_->faulted()) {
                return {written, false, KHAOZ_AUDIO_DECODE_IO_FAULT};
            }
            if (frames == 0) {
                if ((declared_frames_ != unknown_count && mp3_.currentPCMFrame < declared_frames_) ||
                    (mp3_.streamLength != unknown_count && frame_end_ < mp3_.streamLength)) {
                    return {written, false, KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
                }
                return {written, true};
            }
            if (mp3_.mp3FrameChannels != channels() || mp3_.mp3FrameSampleRate != sample_rate()) {
                return {written, false, KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT};
            }

            frame_end_ = mp3_.streamCursor - mp3_.dataSize;
            auto output = destination.subspan(static_cast<size_t>(written) * channels(), frames * channels());
            std::ranges::transform(std::span(pcm_).first(output.size()), output.begin(), to_pcm);
            written += static_cast<uint32_t>(frames);
        }
        return {written};
    }
};

template <typename T> OpenResult open_miniaudio(std::unique_ptr<AudioSource> file) {
    auto decoder = std::make_unique<T>(std::move(file));
    const auto reason = decoder->initialize();
    return {reason == KHAOZ_AUDIO_DECODE_NONE ? std::move(decoder) : nullptr, reason};
}

} // namespace

bool ends_on_mp3_frame(std::span<const uint8_t> bytes) noexcept {
    const auto size = static_cast<int>(bytes.size());
    int free_format_size = 0;
    int frame_bytes = 0;
    const auto start = ma_dr_mp3d_find_frame(bytes.data(), size, &free_format_size, &frame_bytes);
    if (frame_bytes == 0) {
        return false;
    }

    const auto* first = bytes.data() + start;
    if (MA_DR_MP3_HDR_GET_LAYER(first) != 1) {
        return false;
    }
    for (auto cursor = start; cursor < size;) {
        const auto* header = bytes.data() + cursor;
        if (size - cursor < MA_DR_MP3_HDR_SIZE || !ma_dr_mp3_hdr_compare(first, header)) {
            return false;
        }
        const auto length = ma_dr_mp3_hdr_frame_bytes(header, free_format_size) + ma_dr_mp3_hdr_padding(header);
        if (length < MA_DR_MP3_HDR_SIZE || length > size - cursor) {
            return false;
        }
        cursor += length;
    }
    return true;
}

OpenResult open_wav(std::unique_ptr<AudioSource> file) { return open_miniaudio<WavDecoder>(std::move(file)); }

OpenResult open_mp3(std::unique_ptr<AudioSource> file) { return open_miniaudio<Mp3Decoder>(std::move(file)); }

} // namespace khaoz::audio
