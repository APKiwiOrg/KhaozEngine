#pragma once

#include <optional>

namespace khaoz::audio {

template <typename Id>
bool continue_playback_search(bool playback, bool is_default, const Id& id, std::optional<Id>& selected) noexcept {
    if (playback && is_default) {
        selected = id;
        return false;
    }
    return true;
}

} // namespace khaoz::audio
