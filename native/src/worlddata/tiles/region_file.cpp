#include "region_file.hpp"

#include "byte_codec.hpp"
#include "file_limits.hpp"

#include <array>

namespace khaoz::worlddata::tiles {
namespace {

std::optional<std::string> normalized_hash(std::optional<std::u16string_view> expected) {
    constexpr auto hex_digits = 2 * sizeof(digest256);
    if (!expected || expected->size() != hex_digits)
        return std::nullopt;
    std::string lower;
    lower.reserve(hex_digits);
    for (auto unit : *expected) {
        if (unit >= u'A' && unit <= u'F')
            unit = static_cast<char16_t>(unit + (u'a' - u'A'));
        if ((unit < u'0' || unit > u'9') && (unit < u'a' || unit > u'f'))
            return std::nullopt;
        lower.push_back(static_cast<char>(unit));
    }
    return lower;
}

void set_region(refusal_detail& refusal, region_coord key) noexcept {
    refusal.rx = key.rx;
    refusal.rz = key.rz;
}

struct region_lookup {
    std::optional<std::u16string_view> expected;
    std::optional<std::string> normalized;
    region_coord key;
    std::string source;

    khaoz_status attempt(const std::filesystem::path& directory, std::span<const files::entry_name> path,
                         verified_region_file& file, refusal_detail& refusal) const {
        auto opened = files::read_folder::open(directory);
        if (const auto* failure = std::get_if<files::error>(&opened))
            return failed_read(*failure, refusal);
        auto read = std::get<files::read_folder>(opened).read(path, {file_limits::region_bytes});
        if (const auto* failure = std::get_if<files::error>(&read))
            return failed_read(*failure, refusal);
        auto& bytes = std::get<files::file_bytes>(read).bytes;
        auto actual = digest_hex(sha256(bytes));
        if (!normalized || actual != *normalized) {
            refusal.reason = KHAOZ_TILES_REASON_REGION_HASH_MISMATCH;
            refusal.source_name = source;
            refusal.actual_hash = std::move(actual);
            if (expected)
                refusal.expected_hash_units.emplace(*expected);
            set_region(refusal, key);
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        file = {std::move(bytes), source, false};
        return KHAOZ_OK;
    }

    khaoz_status failed_read(const files::error& error, refusal_detail& refusal) const {
        const auto status = refuse_file_read(refusal, error, KHAOZ_TILES_REASON_REGION_READ_FAILED, source, true);
        if (status == KHAOZ_ERROR_INVALID_ARGUMENT)
            set_region(refusal, key);
        return status;
    }
};

} // namespace

khaoz_status read_region_file(std::u16string_view directory, region_coord key,
                              std::optional<std::u16string_view> expected, verified_region_file& file,
                              refusal_detail& refusal) {
    const auto name = "r_" + std::to_string(key.rx) + "_" + std::to_string(key.rz) + ".json";
    const std::array normal{engine_file_name(u"regions"), engine_file_name(std::u16string(name.begin(), name.end()))};
    const region_lookup lookup{expected, normalized_hash(expected), key, file_source(directory, normal)};
    const auto path = native_file_path(directory);
    const auto read = [&](region_file_name candidate, verified_region_file& bytes, refusal_detail& reject) {
        if (candidate == region_file_name::staged && lookup.normalized) {
            const auto spelling = name + "." + *lookup.normalized + ".new";
            const std::array staged{normal.front(), engine_file_name(std::u16string(spelling.begin(), spelling.end()))};
            return lookup.attempt(path, staged, bytes, reject);
        }
        return lookup.attempt(path, normal, bytes, reject);
    };
    return select_region_file(lookup.normalized.has_value(), file, refusal, read);
}

} // namespace khaoz::worlddata::tiles
