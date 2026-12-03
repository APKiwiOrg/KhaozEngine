#include "wav_chunks.hpp"

#include <array>
#include <cstring>
#include <limits>

namespace khaoz::audio {

bool validate_wav_chunks(AudioSource& source) noexcept {
    constexpr int64_t riff_header_bytes = 12;
    constexpr int64_t chunk_header_bytes = 8;
    const auto pcm_position = source.tell();
    if (pcm_position < 0 || !source.seek(0, SeekOrigin::end)) {
        return false;
    }
    const auto length = source.tell();
    if (length < riff_header_bytes || !source.seek(riff_header_bytes, SeekOrigin::begin)) {
        return false;
    }

    for (auto position = riff_header_bytes; length - position >= chunk_header_bytes;) {
        std::array<uint8_t, chunk_header_bytes> header{};
        if (source.read(header.data(), 1, header.size()) != header.size()) {
            return false;
        }
        const auto size = static_cast<uint32_t>(header[4]) | (static_cast<uint32_t>(header[5]) << 8u) |
                          (static_cast<uint32_t>(header[6]) << 16u) | (static_cast<uint32_t>(header[7]) << 24u);
        if (size > static_cast<uint32_t>(std::numeric_limits<int32_t>::max())) {
            return false;
        }
        position += chunk_header_bytes;
        const auto padded = size + (size & 1u);
        if (padded > static_cast<uint64_t>(length - position)) {
            // Truncated PCM remains a read failure, as in the managed WAV decoder.
            if (std::memcmp(header.data(), "data", 4) != 0) {
                return false;
            }
            break;
        }
        position += padded;
        if (!source.seek(position, SeekOrigin::begin)) {
            return false;
        }
    }

    return source.seek(pcm_position, SeekOrigin::begin);
}

} // namespace khaoz::audio
