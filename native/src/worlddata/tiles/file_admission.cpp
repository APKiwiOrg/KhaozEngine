#include "file_admission.hpp"

#include "../json/token_reader.hpp"
#include "../json/utf16_text.hpp"
#include "file_limits.hpp"

#include <array>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr auto path_separator = static_cast<char16_t>(std::filesystem::path::preferred_separator);

bool ends_with_separator(std::u16string_view path) noexcept {
    return path.ends_with(u'/') || path.ends_with(path_separator);
}

manifest_cause read_cause(const files::error& error, bool byte_input) noexcept {
    switch (error.reason) {
    case files::io_reason::file_missing:
        return manifest_cause::file_not_found;
    case files::io_reason::directory_missing:
        return manifest_cause::directory_not_found;
    case files::io_reason::access_denied:
        return manifest_cause::access_denied;
    case files::io_reason::read_changed:
        if (byte_input && error.actual && error.limit && *error.actual < *error.limit)
            return manifest_cause::end_of_stream;
        break;
    default:
        break;
    }
    return manifest_cause::io;
}

} // namespace

std::filesystem::path native_file_path(std::u16string_view path) {
#if defined(_WIN32)
    return std::filesystem::path(std::wstring(path.begin(), path.end()));
#else
    std::string utf8;
    json::append_utf8(utf8, path);
    return std::filesystem::path(std::move(utf8));
#endif
}

files::entry_name engine_file_name(std::u16string_view spelling) {
    auto parsed = files::entry_name::parse(spelling);
    if (auto* name = std::get_if<files::entry_name>(&parsed))
        return std::move(*name);
    if (std::get<files::error>(parsed).reason == files::io_reason::out_of_memory)
        throw std::bad_alloc{};
    throw std::logic_error("Invalid engine file name");
}

std::string file_source(std::u16string_view directory, std::span<const files::entry_name> relative) {
    std::u16string path(directory);
    for (const auto& name : relative) {
        if (!path.empty() && !ends_with_separator(path))
            path.push_back(path_separator);
        path.append(name.text());
    }
    std::string source;
    json::append_utf8(source, path);
    return source;
}

khaoz_status refuse_file_limit(refusal_detail& refusal, std::string_view source, file_bound bound) {
    refusal.set({manifest_input_tag::original, {}, source}, KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED, bound.field);
    refusal.limit = static_cast<std::int64_t>(bound.limit);
    const auto ceiling = static_cast<std::uint64_t>(INT64_MAX);
    refusal.actual = bound.actual <= ceiling ? static_cast<std::int64_t>(bound.actual) : INT64_MAX;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status refuse_file_read(refusal_detail& refusal, const files::error& error, khaoz_tiles_refusal_reason reason,
                              std::string_view source, bool byte_input) {
    if (error.reason == files::io_reason::out_of_memory)
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    if (error.reason == files::io_reason::limit_exceeded) {
        if (!error.actual || !error.limit)
            return KHAOZ_ERROR_INTERNAL;
        return refuse_file_limit(refusal, source, {"bytes", *error.actual, *error.limit});
    }
    const bool unsafe = error.reason == files::io_reason::unsafe_path;
    refusal.set({manifest_input_tag::original, {}, source},
                unsafe ? KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE : reason);
    if (!unsafe)
        refusal.cause = read_cause(error, byte_input);
    if (error.system_error != 0)
        refusal.file_system_error = error.system_error;
    if (error.reason == files::io_reason::read_changed) {
        if (error.limit)
            refusal.limit = static_cast<std::int64_t>(*error.limit);
        if (error.actual)
            refusal.actual = static_cast<std::int64_t>(*error.actual);
    }
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status refuse_file_read(refusal_detail& refusal, const files::read_failure& failure,
                              khaoz_tiles_refusal_reason reason, std::string_view source, bool byte_input) {
    using files::io_reason;
    constexpr std::array reasons{
        io_reason::file_missing, io_reason::directory_missing, io_reason::not_regular,       io_reason::limit_exceeded,
        io_reason::read_changed, io_reason::access_denied,     io_reason::sharing_violation, io_reason::io,
        io_reason::out_of_memory};
    const files::error error{reasons[static_cast<std::size_t>(failure.reason)], files::operation::read,
                             failure.system_error, failure.expected_bytes, failure.actual_bytes};
    return refuse_file_read(refusal, error, reason, source, byte_input);
}

khaoz_status check_json_budget(manifest_input input, refusal_detail& refusal) {
    try {
        json::token_reader reader(input.utf8);
        std::uint64_t count = 0;
        for (auto token = reader.read(); token != json::token::end; token = reader.read()) {
            if (token == json::token::end_array || token == json::token::end_object)
                continue;
            if (++count > file_limits::json_tokens)
                return refuse_file_limit(refusal, input.source_name, {"jsonTokens", count, file_limits::json_tokens});
        }
    } catch (const json::read_error&) {
        // The compatibility reader still decides syntax and the first DTO conversion error.
        return KHAOZ_OK;
    }
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
