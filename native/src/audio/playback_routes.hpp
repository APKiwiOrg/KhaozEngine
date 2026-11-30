#pragma once

#include <optional>
#include <string_view>

namespace khaoz::audio {

template <typename Id>
bool continue_playback_search(bool playback, bool is_default, const Id& id, std::optional<Id>& selected) noexcept {
    if (playback && is_default) {
        selected = id;
        return false;
    }
    return true;
}

inline bool alsa_route_changed(std::optional<std::string_view> opened,
                               std::optional<std::string_view> current) noexcept {
    return current && opened != current;
}

} // namespace khaoz::audio
