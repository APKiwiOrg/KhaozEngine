#include "decoder.hpp"

#include "audio_file.hpp"
#include "decoder_codecs.hpp"

#include <cstdint>
#include <string_view>

namespace khaoz::audio {
namespace {

enum class Format : std::uint8_t { unsupported, wav, mp3, vorbis };

Format format_for(std::string_view path) noexcept {
    if (const auto separator = path.find_last_of("/\\"); separator != std::string_view::npos) {
        path.remove_prefix(separator + 1);
    }
    const auto dot = path.find_last_of('.');
    if (dot == std::string_view::npos || path.size() - dot != 4) {
        return Format::unsupported;
    }
    char extension[3];
    for (size_t index = 0; index < sizeof(extension); ++index) {
        const char ch = path[dot + index + 1];
        extension[index] = ch >= 'A' && ch <= 'Z' ? static_cast<char>(ch + ('a' - 'A')) : ch;
    }
    const std::string_view ext(extension, sizeof(extension));
    if (ext == "wav") {
        return Format::wav;
    }
    if (ext == "mp3") {
        return Format::mp3;
    }
    return ext == "ogg" ? Format::vorbis : Format::unsupported;
}

} // namespace

OpenResult open_decoder(const char* path) {
    auto file = std::make_unique<AudioFile>(path);
    if (file->open_reason != KHAOZ_AUDIO_DECODE_NONE) {
        return {nullptr, file->open_reason};
    }
    return open_decoder(path, std::move(file));
}

OpenResult open_decoder(const char* path, std::unique_ptr<AudioSource> source) {
    switch (format_for(path)) {
    case Format::wav:
        return open_wav(std::move(source));
    case Format::mp3:
        return open_mp3(std::move(source));
    case Format::vorbis:
        return open_vorbis(std::move(source));
    case Format::unsupported:
        break;
    }
    return {nullptr, KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT};
}

} // namespace khaoz::audio
