#include "recorded_frame_diagnostics.hpp"

#include "abi/abi_guard.hpp"
#include "buffer_limits.hpp"

#include <algorithm>

namespace khaoz::render {

std::optional<recorded_lut> recorded_frame_values::image(uint32_t kind) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE:
        return outline_coverage;
    case KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE:
        return outline_visible;
    case KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH:
        return outline_visible_depth;
    default:
        return std::nullopt;
    }
}

void recorded_frame_diagnostics::keep_upload(uint32_t kind, std::span<const std::byte> bytes) {
    if (!keeps_uploads_)
        return;
    std::erase_if(uploads_, [&](const kept_upload& kept) { return kept.kind == kind; });
    uploads_.push_back({kind, {bytes.begin(), bytes.end()}});
}

std::span<const std::byte> recorded_frame_diagnostics::upload(uint32_t kind) const noexcept {
    const auto entry = std::ranges::find(uploads_, kind, &kept_upload::kind);
    if (entry == uploads_.end())
        return {};
    return entry->bytes;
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
    if (!copy_payload(payload, output.destination, output.capacity, output.size)) {
        refusal.reason = KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY;
        refusal.expected = payload.size();
        refusal.actual = output.destination == nullptr ? 0 : output.capacity;
        abi::set_last_error("The recorded diagnostics destination is too small");
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    return KHAOZ_OK;
}

} // namespace khaoz::render
