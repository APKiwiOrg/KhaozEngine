#pragma once

#include "audio_file.hpp"
#include "decoder.hpp"

namespace khaoz::audio {

OpenResult open_wav(std::unique_ptr<AudioSource> file);
OpenResult open_mp3(std::unique_ptr<AudioSource> file);
OpenResult open_vorbis(std::unique_ptr<AudioSource> file);

} // namespace khaoz::audio
