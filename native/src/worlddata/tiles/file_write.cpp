#include "file_write.hpp"

#include "../json/utf16_text.hpp"

#include <cmath>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

void write_text(json::writer& out, const text_ref& text) {
    if (const auto* bytes = text.bytes())
        out.value(*bytes);
    else if (text)
        out.value(spelled_text(text));
    else
        out.value(nullptr);
}

} // namespace

void refuse_write(refusal_detail& error, khaoz_tiles_write_reason reason, std::optional<std::string> field) {
    error.write_reason = reason;
    error.field = std::move(field);
    throw write_refused{};
}

void refuse_write(refusal_detail& error, khaoz_tiles_refusal_reason reason) {
    error.reason = reason;
    throw write_refused{};
}

void name_region(refusal_detail& error, region_coord region) {
    error.rx = region.rx;
    error.rz = region.rz;
}

const admission& require_covered(const version& snapshot, khaoz_tiles_operation operation, refusal_detail& error,
                                 region_coord key) {
    const auto* state = admission_of(snapshot);
    requirement request{};
    request.context.expected_lineage = state ? state->lineage : 0;
    request.operation = static_cast<std::uint8_t>(operation);
    request.rx = key.rx;
    request.rz = key.rz;
    const auto result = admit(snapshot, request);
    if (!result.reason)
        return *state;
    error.admission_reason = result.reason;
    if (!result.field.empty()) {
        error.field.emplace(result.field);
        name_region(error, key);
    }
    throw write_refused{};
}

std::string spelled_text(const text_ref& text) {
    if (const auto* bytes = text.bytes())
        return std::string(*bytes);
    std::string spelled;
    if (const auto* units = text.units())
        json::append_utf8(spelled, *units);
    return spelled;
}

std::string spelled_text(const manifest_text& text) { return spelled_text(text_ref(text)); }

void write_member(json::writer& out, std::string_view name, const text_ref& text) {
    if (!text)
        return;
    out.name(name);
    write_text(out, text);
}

void write_member(json::writer& out, std::string_view name, const tags_ref& tags) {
    if (!tags)
        return;
    out.name(name);
    out.begin_array();
    for (const auto tag : tags.texts())
        write_text(out, tag);
    out.end_array();
}

void write_member(json::writer& out, std::string_view name, const nullable_manifest_text& text) {
    write_member(out, name, text_ref(text));
}

void write_member(json::writer& out, std::string_view name, const std::optional<manifest_text_rows>& rows) {
    write_member(out, name, tags_ref(rows));
}

void write_number(json::writer& out, number_place place, float value, refusal_detail& error) {
    if (!std::isfinite(value)) {
        std::string path(place.owner);
        if (!path.empty())
            path.push_back('.');
        path += place.name;
        refuse_write(error, KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE, std::move(path));
    }
    write_member(out, place.name, value);
}

} // namespace khaoz::worlddata::tiles
