#include "platform_state.hpp"

#include <algorithm>
#include <array>
#include <limits>

namespace khaoz::platform {
namespace {

constexpr std::array buttons{
    SDL_GAMEPAD_BUTTON_SOUTH,      SDL_GAMEPAD_BUTTON_EAST,          SDL_GAMEPAD_BUTTON_WEST,
    SDL_GAMEPAD_BUTTON_NORTH,      SDL_GAMEPAD_BUTTON_LEFT_SHOULDER, SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER,
    SDL_GAMEPAD_BUTTON_BACK,       SDL_GAMEPAD_BUTTON_START,         SDL_GAMEPAD_BUTTON_GUIDE,
    SDL_GAMEPAD_BUTTON_LEFT_STICK, SDL_GAMEPAD_BUTTON_RIGHT_STICK,   SDL_GAMEPAD_BUTTON_DPAD_UP,
    SDL_GAMEPAD_BUTTON_DPAD_DOWN,  SDL_GAMEPAD_BUTTON_DPAD_LEFT,     SDL_GAMEPAD_BUTTON_DPAD_RIGHT,
};
static_assert(buttons.size() == KHAOZ_PLATFORM_GAMEPAD_BUTTON_DPAD_RIGHT + 1);

constexpr auto positive_axis_max = static_cast<float>(std::numeric_limits<int16_t>::max());
constexpr auto negative_axis_max = -static_cast<float>(std::numeric_limits<int16_t>::min());

float stick(SDL_Gamepad* gamepad, SDL_GamepadAxis axis) {
    const auto value = static_cast<float>(SDL_GetGamepadAxis(gamepad, axis));
    return value / (value < 0 ? negative_axis_max : positive_axis_max);
}

float trigger(SDL_Gamepad* gamepad, SDL_GamepadAxis axis) {
    const auto value = static_cast<float>(SDL_GetGamepadAxis(gamepad, axis));
    return std::max(value, 0.0f) / positive_axis_max;
}

uint32_t down_buttons(SDL_Gamepad* gamepad) {
    uint32_t down = 0;
    for (size_t i = 0; i < buttons.size(); ++i) {
        if (SDL_GetGamepadButton(gamepad, buttons.at(i)))
            down |= uint32_t{1} << i;
    }
    return down;
}

} // namespace

void CloseGamepad::operator()(SDL_Gamepad* gamepad) const { SDL_CloseGamepad(gamepad); }

void Gamepads::connect(SDL_JoystickID id) {
    if (live_.contains(id))
        return;
    std::unique_ptr<SDL_Gamepad, CloseGamepad> gamepad(SDL_OpenGamepad(id));
    if (gamepad != nullptr)
        live_.emplace(id, std::move(gamepad));
}

void Gamepads::disconnect(SDL_JoystickID id) { live_.erase(id); }

void Gamepads::sample() {
    snapshot_.reserve(live_.size());
    snapshot_.clear();
    for (const auto& [id, device] : live_) {
        SDL_Gamepad* gamepad = device.get();
        if (!SDL_GamepadConnected(gamepad))
            continue;
        snapshot_.push_back({
            .instance_id = id,
            .buttons_down = down_buttons(gamepad),
            .left_x = stick(gamepad, SDL_GAMEPAD_AXIS_LEFTX),
            .left_y = stick(gamepad, SDL_GAMEPAD_AXIS_LEFTY),
            .right_x = stick(gamepad, SDL_GAMEPAD_AXIS_RIGHTX),
            .right_y = stick(gamepad, SDL_GAMEPAD_AXIS_RIGHTY),
            .left_trigger = trigger(gamepad, SDL_GAMEPAD_AXIS_LEFT_TRIGGER),
            .right_trigger = trigger(gamepad, SDL_GAMEPAD_AXIS_RIGHT_TRIGGER),
        });
    }
}

void Gamepads::clear() {
    snapshot_.clear();
    live_.clear();
}

const std::vector<khaoz_platform_gamepad>& Gamepads::snapshot() const { return snapshot_; }

} // namespace khaoz::platform
