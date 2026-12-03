#pragma once

#include "audio_file.hpp"

namespace khaoz::audio {

bool validate_wav_chunks(AudioSource& source) noexcept;

} // namespace khaoz::audio
