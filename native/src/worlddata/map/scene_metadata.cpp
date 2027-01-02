#include "scene_metadata.hpp"

#include <algorithm>
#include <limits>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

constexpr auto signed_limit = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());

constexpr std::uint64_t capped_add(std::uint64_t used, std::uint64_t extra) noexcept {
    return extra > std::numeric_limits<std::uint64_t>::max() - used ? std::numeric_limits<std::uint64_t>::max()
                                                                    : used + extra;
}

std::optional<refusal> capacity(std::string_view budget, std::uint64_t attempted, std::int64_t allowed) noexcept {
    if (allowed < 0)
        return refusal(refusal_reason::value_outside_range).budget(budget).actual_integer(allowed).minimum_integer(0);
    if (attempted > static_cast<std::uint64_t>(allowed)) {
        auto detail = refusal(refusal_reason::work_capacity_exceeded).budget(budget).limit(allowed);
        if (attempted <= signed_limit)
            detail.actual_count(static_cast<std::int64_t>(attempted));
        return detail;
    }
    return {};
}

} // namespace

std::optional<refusal> scene_scan::admit_tiles(std::uint64_t count) const noexcept {
    return capacity("MaxTiles", count, limits_.tiles);
}

std::optional<refusal> scene_scan::scan(std::uint64_t bytes) noexcept {
    const auto attempted = capped_add(static_cast<std::uint64_t>(work_.scanned_bytes), bytes);
    if (auto error = capacity("MaxScannedBytes", attempted, limits_.scanned_bytes))
        return error;
    work_.scanned_bytes = static_cast<std::int64_t>(attempted);
    return {};
}

std::optional<refusal> scene_scan::scratch(std::uint64_t bytes) const noexcept {
    const auto current = capped_add(static_cast<std::uint64_t>(work_.retained_bytes), working_bytes_);
    return capacity("MaxMetadataBytes", capped_add(current, bytes), limits_.metadata_bytes);
}

std::optional<refusal> scene_scan::reserve_working_bytes(std::uint64_t bytes) noexcept {
    if (auto error = scratch(bytes))
        return error;
    working_bytes_ += bytes;
    return {};
}

std::optional<refusal> scene_scan::retain_bytes(std::uint64_t bytes) noexcept { return keep(bytes, false); }

std::optional<refusal> scene_scan::keep(std::uint64_t bytes, bool is_thing) noexcept {
    if (auto error = scratch(bytes))
        return error;
    if (payer_ != nullptr && !payer_->pay(bytes, is_thing))
        return refusal(refusal_reason::work_capacity_exceeded).budget("MaxMetadataBytes");
    work_.retained_bytes += static_cast<std::int64_t>(bytes);
    return {};
}

std::optional<refusal> scene_scan::retain(std::uint64_t bytes, std::uint64_t memberships) noexcept {
    if (auto error =
            capacity("MaxMetadataRows", static_cast<std::uint64_t>(work_.metadata_rows) + 1, limits_.metadata_rows))
        return error;
    if (auto error = capacity("MaxMembershipsPerResource", memberships, limits_.memberships_per_resource))
        return error;
    if (auto error = capacity("MaxMemberships", static_cast<std::uint64_t>(work_.memberships) + memberships,
                              limits_.memberships))
        return error;
    if (auto error = keep(capped_add(bytes, 512U + memberships * 16U), true))
        return error;
    ++work_.metadata_rows;
    work_.memberships += static_cast<std::int64_t>(memberships);
    return {};
}

void scene_scan::count_roof_name(std::string_view name) noexcept {
    constexpr std::int64_t row_bytes = 64;
    work_.roof_name_bytes += row_bytes + static_cast<std::int64_t>(name.size());
}

scene_scan_work scene_scan::work(bool accepted) const noexcept {
    auto result = work_;
    if (!accepted)
        result.retained_bytes = result.roof_name_bytes = result.footprint_bytes = 0;
    return result;
}

} // namespace khaoz::worlddata::map
