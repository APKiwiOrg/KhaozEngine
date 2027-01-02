#include "folder_answers.hpp"

#include "root_surfaces.hpp"

#include "../json/js_escape.hpp"

#include <array>
#include <cstddef>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array<std::string_view, 22> fault_names{"missing",
                                                       "over_limit",
                                                       "wrong_length",
                                                       "wrong_hash",
                                                       "not_a_plain_file",
                                                       "unreadable",
                                                       "cut",
                                                       "malformed",
                                                       "other_version",
                                                       "other_map",
                                                       "other_owner",
                                                       "out_of_range",
                                                       "number_refused",
                                                       "missing_target",
                                                       "newer_revision",
                                                       "rebuild_needed",
                                                       "models_changed",
                                                       "over_budget",
                                                       "out_of_memory",
                                                       "plant_fanout",
                                                       "plant_rule_work",
                                                       "raster_start"};
static_assert(fault_names.size() == static_cast<std::size_t>(folder_fault::raster_start) + 1);

/// Whether another file stands there than the one that the page names, which a merge explains as well as damage.
bool other_content(folder_fault fault) noexcept {
    return fault == folder_fault::missing || fault == folder_fault::wrong_length || fault == folder_fault::wrong_hash;
}

void append_thing(std::string& text, const named_thing& thing) {
    text.append(thing.kind).append(" \"");
    json::append_escaped(text, thing.name);
    text.push_back('"');
}

} // namespace

std::string_view fault_name(folder_fault fault) noexcept { return fault_names[static_cast<std::size_t>(fault)]; }

std::string describe(const folder_failure& failure) {
    auto text = folder_path(failure.file).value_or("a file outside the range of the format");
    if (failure.line)
        text.append(":").append(std::to_string(*failure.line));
    text.append(": ").append(fault_name(failure.fault));
    if (failure.number)
        text.append(", number ").append(std::to_string(*failure.number));
    if (failure.names) {
        append_thing(text.append(", "), failure.names->thing);
        if (const auto& target = failure.names->target)
            append_thing(text.append(" names "), *target);
    }
    if (failure.expected)
        text.append(", expected ")
            .append(std::to_string(failure.expected->bytes))
            .append(" bytes with SHA-256 ")
            .append(hex_text(failure.expected->sha256));
    if (failure.found_bytes)
        text.append(", found ").append(std::to_string(*failure.found_bytes)).append(" bytes");
    if (failure.found_sha256)
        text.append(" with SHA-256 ").append(hex_text(*failure.found_sha256));
    if (const auto& most = failure.heaviest) {
        append_thing(text.append(", most of them for "), {"surface", most->name});
        text.append(" with ")
            .append(std::to_string(most->floor_bytes))
            .append(" bytes and its paint with ")
            .append(std::to_string(most->paint_bytes))
            .append(" bytes");
    }
    text.append(".");
    if (failure.heaviest)
        text.append(" Make two floors out of it in two squares, or give its paint larger cells.");
    if (failure.fault == folder_fault::rebuild_needed)
        text.append(" Run `rebuild`.");
    else if (failure.fault == folder_fault::raster_start)
        text.append(
            " This version reads only layers whose first sample is 0, so convert the map from format 9 again or "
            "set the layer back to 0.");
    else if (other_content(failure.fault))
        text.append(" Run `rebuild` if you merged or edited. Otherwise take the file from Git.");
    return text;
}

} // namespace khaoz::worlddata::map
