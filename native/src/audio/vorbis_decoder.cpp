#include "decoder_codecs.hpp"
#include "pcm_convert.hpp"

#include <vorbis/vorbisfile.h>

#include <algorithm>
#include <array>
#include <limits>

namespace khaoz::audio {
namespace {

class VorbisDecoder final : public Decoder {
    std::unique_ptr<AudioSource> file_;
    OggVorbis_File vorbis_{};
    bool opened_ = false;
    long first_serial_ = 0;
    uint32_t channels_ = 0;
    uint32_t sample_rate_ = 0;

    static size_t read_file(void* destination, size_t size, size_t count, void* source) noexcept {
        auto& decoder = *static_cast<VorbisDecoder*>(source);
        return decode_cancelled(decoder.cancellation()) ? 0 : decoder.file_->read(destination, size, count);
    }

  public:
    explicit VorbisDecoder(std::unique_ptr<AudioSource> file) : file_(std::move(file)) {}

    ~VorbisDecoder() override {
        if (opened_) {
            ov_clear(&vorbis_);
        }
    }

    khaoz_audio_decode_reason_code initialize() {
        std::array<char, 2048> initial{};
        const auto initial_bytes = file_->read(initial.data(), 1, initial.size());
        if (file_->faulted()) {
            return KHAOZ_AUDIO_DECODE_IO_FAULT;
        }
        if (initial_bytes == 0) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }

        // Vorbisfile seeks a page before its first read callback, so prime libogg's sync buffer.
        const ov_callbacks callbacks{read_file, nullptr, nullptr, nullptr};
        opened_ = ov_open_callbacks(this, &vorbis_, initial.data(), static_cast<long>(initial_bytes), callbacks) == 0;
        if (file_->faulted()) {
            return KHAOZ_AUDIO_DECODE_IO_FAULT;
        }
        if (!opened_) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        const auto* info = ov_info(&vorbis_, 0);
        if (info == nullptr || info->channels <= 0 || info->rate <= 0 ||
            static_cast<unsigned long>(info->rate) > static_cast<uint32_t>(std::numeric_limits<int32_t>::max())) {
            return KHAOZ_AUDIO_DECODE_MALFORMED_DATA;
        }
        channels_ = static_cast<uint32_t>(info->channels);
        sample_rate_ = static_cast<uint32_t>(info->rate);
        first_serial_ = vorbis_.os.serialno;
        return KHAOZ_AUDIO_DECODE_NONE;
    }

    uint32_t channels() const noexcept override { return channels_; }
    uint32_t sample_rate() const noexcept override { return sample_rate_; }

    ReadResult read(std::span<int16_t> destination) override {
        constexpr size_t max_frames_per_packet = 4096;
        const auto capacity = destination.size() / channels();
        uint32_t written = 0;
        while (written < capacity && !decode_cancelled(cancellation())) {
            // NVorbis exposes the first logical stream unless the caller switches streams explicitly.
            if (vorbis_.vd.eofflag != 0 && vorbis_synthesis_pcmout(&vorbis_.vd, nullptr) == 0) {
                return {written, true};
            }
            const bool reached_end_page = ogg_stream_eos(&vorbis_.os) != 0;
            float** pcm = nullptr;
            int bitstream = 0;
            const auto request = static_cast<int>(std::min(capacity - written, max_frames_per_packet));
            const auto frames = ov_read_float(&vorbis_, &pcm, request, &bitstream);
            if (file_->faulted()) {
                return {written, false, KHAOZ_AUDIO_DECODE_IO_FAULT};
            }
            if (frames < 0) {
                return {written, false, KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
            }
            if (frames == 0 || bitstream != 0) {
                const bool clean_end =
                    reached_end_page || (vorbis_.os.serialno == first_serial_ && ogg_stream_eos(&vorbis_.os) != 0);
                return clean_end ? ReadResult{written, true}
                                 : ReadResult{written, false, KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
            }

            const auto count = static_cast<uint32_t>(frames);
            auto output =
                destination.subspan(static_cast<size_t>(written) * channels(), static_cast<size_t>(count) * channels());
            for (uint32_t channel = 0; channel < channels(); ++channel) {
                const std::span channel_pcm(pcm[channel], count);
                for (uint32_t frame = 0; frame < count; ++frame) {
                    output[frame * channels() + channel] = to_pcm(channel_pcm[frame]);
                }
            }
            written += count;
        }
        return {written, decode_cancelled(cancellation())};
    }
};

} // namespace

OpenResult open_vorbis(std::unique_ptr<AudioSource> file) {
    auto decoder = std::make_unique<VorbisDecoder>(std::move(file));
    const auto reason = decoder->initialize();
    return {reason == KHAOZ_AUDIO_DECODE_NONE ? std::move(decoder) : nullptr, reason};
}

} // namespace khaoz::audio
