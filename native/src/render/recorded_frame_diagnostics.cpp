#include "recorded_frame_diagnostics.hpp"

#include "abi/abi_guard.hpp"

#include <algorithm>
#include <cstring>

namespace khaoz::render {

void recorded_frame_diagnostics::publish(uint32_t kind, std::span<const std::byte> bytes) {
    payloads_.insert_or_assign(kind, std::vector<std::byte>{bytes.begin(), bytes.end()});
}

std::span<const std::byte> recorded_frame_diagnostics::payload(uint32_t kind) const noexcept {
    const auto entry = payloads_.find(kind);
    if (entry == payloads_.end())
        return {};
    return entry->second;
}

void recorded_frame_diagnostics::publish_image(uint32_t kind, gfx::texture_handle image,
                                               const gfx::texture_desc& description) {
    images_.insert_or_assign(kind, recorded_lut{image,
                                                {.width = description.width,
                                                 .height = description.height,
                                                 .format = description.format,
                                                 .usage = gfx::texture_usage::render_target}});
}

std::optional<recorded_lut> recorded_frame_diagnostics::image(uint32_t kind) const noexcept {
    const auto entry = images_.find(kind);
    return entry == images_.end() ? std::nullopt : std::optional{entry->second};
}

khaoz_status recorded_frame_diagnostics::copy(recorded_diagnostics_copy output, khaoz_render_refusal& refusal,
                                              std::span<const recorded_diagnostic_reader> readers) const noexcept {
    output.size = 0;
    refusal.descriptor_value = output.kind;
    if (!recorded) {
        refusal.reason = KHAOZ_RENDER_REASON_FRAME_NOT_RECORDED;
        abi::set_last_error("The renderer has no recorded frame");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    const auto reader = std::ranges::find(readers, output.kind, &recorded_diagnostic_reader::kind);
    if (reader == readers.end()) {
        refusal.reason = KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_KIND;
        abi::set_last_error("The recorded diagnostics kind is unknown");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    const auto payload = reader->read(*this);
    output.size = static_cast<uint32_t>(payload.size());
    if (output.destination == nullptr && output.capacity == 0)
        return KHAOZ_OK;
    if (output.destination == nullptr || output.capacity < output.size) {
        refusal.reason = KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY;
        refusal.expected = output.size;
        refusal.actual = output.destination == nullptr ? 0 : output.capacity;
        abi::set_last_error("The recorded diagnostics destination is too small");
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }

    if (!payload.empty())
        std::memcpy(output.destination, payload.data(), payload.size());
    return KHAOZ_OK;
}

} // namespace khaoz::render
