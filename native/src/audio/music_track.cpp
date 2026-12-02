#include "music_track.hpp"

#include <utility>

namespace khaoz::audio {

MusicTrack::MusicTrack(std::unique_ptr<Decoder> decoder, float initial_gain,
                       std::shared_ptr<const DecodeCancellation> cancellation)
    : sample_rate_(decoder->sample_rate()), channels_(decoder->channels()), decoder_(std::move(decoder)),
      gain(initial_gain) {
    decoder_->set_cancellation(std::move(cancellation));
}

MusicBlock MusicTrack::read() {
    MusicBlock block;
    block.decoded = decoder_->read(std::span(block.samples).first(mix_block_frames * channels_));
    auto& decoded = block.decoded;
    if (decoded.frames > mix_block_frames ||
        (decoded.frames == 0 && !decoded.end && decoded.reason == KHAOZ_AUDIO_DECODE_NONE)) {
        decoded = {.reason = KHAOZ_AUDIO_DECODE_MALFORMED_DATA};
    }
    if (decoded.end || decoded.reason != KHAOZ_AUDIO_DECODE_NONE) {
        decoder_.reset();
    }
    return block;
}

void MusicTrack::append(const MusicBlock& block) noexcept {
    for (size_t i = 0; i < block.decoded.frames; ++i) {
        pcm_[(first_ + count_ + i) % capacity] = pcm_frame(block.samples, i, channels_);
    }
    count_ += block.decoded.frames;
    starved_ = false;
    fault_ = block.decoded.reason;
    finished_ = block.decoded.end || fault_ != KHAOZ_AUDIO_DECODE_NONE;
}

size_t MusicTrack::render(MixBlock& block) noexcept {
    if (paused) {
        return 0;
    }

    constexpr auto output_rate = KHAOZ_AUDIO_MIX_SAMPLE_RATE;
    for (size_t frame = 0; frame < mix_block_frames; ++frame) {
        const auto next_phase = phase_ + sample_rate_;
        const auto consumed = static_cast<size_t>(next_phase / output_rate);
        const auto required = std::max(consumed, phase_ == 0 ? size_t{1} : size_t{2});
        if (count_ == 0 || (!finished_ && count_ < required)) {
            starved_ = !finished_;
            return starved_ ? mix_block_frames - frame : 0;
        }

        const auto& current = pcm_[first_];
        const auto& next = count_ > 1 ? pcm_[(first_ + 1) % capacity] : current;
        const auto fraction = static_cast<float>(phase_) / static_cast<float>(output_rate);
        const auto sample = interpolate(current, next, fraction);
        block[frame * mix_channels] += sample.left * gain;
        block[frame * mix_channels + 1] += sample.right * gain;
        phase_ = next_phase % output_rate;
        const auto advanced = std::min(count_, consumed);
        first_ = (first_ + advanced) % capacity;
        count_ -= advanced;
    }
    starved_ = false;
    return 0;
}

void MusicTrack::report(khaoz_audio_status& status) const noexcept {
    if (finished_ && count_ == 0) {
        status.music_state = fault_ == KHAOZ_AUDIO_DECODE_NONE ? KHAOZ_AUDIO_MUSIC_EOF : KHAOZ_AUDIO_MUSIC_FAULT;
        status.music_decode_reason = fault_;
    } else if (paused) {
        status.music_state = KHAOZ_AUDIO_MUSIC_PAUSED;
    } else {
        status.music_state = starved_ ? KHAOZ_AUDIO_MUSIC_UNDERRUN : KHAOZ_AUDIO_MUSIC_PLAYING;
    }
}

} // namespace khaoz::audio
