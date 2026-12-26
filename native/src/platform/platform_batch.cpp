#include "platform_state.hpp"

#include <algorithm>

namespace khaoz::platform {

EventBuffer::EventBuffer() {
    events.reserve(event_limit);
    text.reserve(text_limit);
}

void EventBuffer::clear() {
    events.clear();
    text.clear();
}

void Window::enqueue(khaoz_platform_event event, std::string_view utf8) {
    if (overrun_)
        return;
    if (pending_.events.size() == EventBuffer::event_limit ||
        utf8.size() > EventBuffer::text_limit - pending_.text.size()) {
        lose_input();
        return;
    }

    if (!utf8.empty()) {
        event.text_offset = static_cast<uint32_t>(pending_.text.size());
        event.text_bytes = static_cast<uint32_t>(utf8.size());
        pending_.text.insert(pending_.text.end(), utf8.begin(), utf8.end());
    }
    pending_.events.push_back(event);
}

void Window::lose_input() {
    overrun_ = true;
    pending_.clear();
    finger_.reset();
}

khaoz_status Window::poll(const khaoz_platform_poll_request& request, khaoz_platform_poll_result& result,
                          const std::vector<khaoz_platform_gamepad>& gamepads, uint64_t new_id) {
    if (request.batch_id == 0) {
        if (overrun_) {
            retained_.id = 0;
            result.metrics = metrics();
            overrun_ = false;
            khaoz_platform_event reset{};
            reset.kind = KHAOZ_PLATFORM_EVENT_INPUT_RESET;
            reset.code = focused ? 1u : 0u;
            enqueue(reset);
            return refuse(result.result, KHAOZ_ERROR_FAULTED, KHAOZ_PLATFORM_REASON_OVERFLOW,
                          "Window input queue overran");
        }

        retained_.gamepads = gamepads;
        retained_.metrics = metrics();
        std::swap(pending_, retained_.input);
        pending_.clear();
        retained_.id = new_id;
    } else if (request.batch_id != retained_.id) {
        return refuse(result.result, KHAOZ_ERROR_STALE_HANDLE, KHAOZ_PLATFORM_REASON_STALE_HANDLE,
                      "Window input batch is stale");
    }

    result.event_count = static_cast<uint32_t>(retained_.input.events.size());
    result.gamepad_count = static_cast<uint32_t>(retained_.gamepads.size());
    result.text_bytes = static_cast<uint32_t>(retained_.input.text.size());
    result.metrics = retained_.metrics;
    result.batch_id = retained_.id;

    if (result.event_count > request.event_capacity || result.gamepad_count > request.gamepad_capacity ||
        result.text_bytes > request.text_capacity) {
        return refuse(result.result, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_PLATFORM_REASON_CAPACITY,
                      "Window input buffers are too small");
    }
    if (result.event_count != 0)
        std::ranges::copy(retained_.input.events, request.events);
    if (result.gamepad_count != 0)
        std::ranges::copy(retained_.gamepads, request.gamepads);
    if (result.text_bytes != 0)
        std::ranges::copy(retained_.input.text, request.text);
    return KHAOZ_OK;
}

} // namespace khaoz::platform
