#pragma once

#include "../json/json_writer.hpp"
#include "admission.hpp"
#include "manifest_text.hpp"

#include <cstdint>
#include <exception>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::tiles {

/// Ends a write. The refusal already says why.
struct write_refused final : std::exception {};

[[noreturn]] void refuse_write(refusal_detail& error, khaoz_tiles_write_reason reason,
                               std::optional<std::string> field = std::nullopt);
/// The same for what a load of the file would refuse too.
[[noreturn]] void refuse_write(refusal_detail& error, khaoz_tiles_refusal_reason reason);

void name_region(refusal_detail& error, region_coord region);

/// The admission of a version that covers what the operation needs, or a refusal that names what is missing.
[[nodiscard]] const admission& require_covered(const version& snapshot, khaoz_tiles_operation operation,
                                               refusal_detail& error, region_coord key = {});

/// A text in the spelling of a file, where half a surrogate pair is U+FFFD.
[[nodiscard]] std::string spelled_text(const text_ref& text);
[[nodiscard]] std::string spelled_text(const manifest_text& text);

template <class T> void write_member(json::writer& out, std::string_view name, const T& value) {
    out.name(name);
    out.value(value);
}

void write_place(json::writer& out, const auto& item) {
    write_member(out, "x", item.x);
    write_member(out, "z", item.z);
    write_member(out, "plane", item.plane);
}

/// A null text leaves its member out.
void write_member(json::writer& out, std::string_view name, const text_ref& text);
/// Null tags leave their member out, and a null tag is null.
void write_member(json::writer& out, std::string_view name, const tags_ref& tags);
void write_member(json::writer& out, std::string_view name, const nullable_manifest_text& text);
/// Null rows leave their member out, and a null row is null.
void write_member(json::writer& out, std::string_view name, const std::optional<manifest_text_rows>& rows);

struct number_place {
    /// Empty at the root of a file.
    std::string_view owner;
    std::string_view name;
};

/// Refuses a number that JSON cannot hold and names its place.
void write_number(json::writer& out, number_place place, float value, refusal_detail& error);

} // namespace khaoz::worlddata::tiles
