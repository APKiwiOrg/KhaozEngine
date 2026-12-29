#pragma once

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "terrain_canonical.hpp"

#include <algorithm>
#include <cstdint>
#include <limits>
#include <string_view>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

inline constexpr std::uint64_t terrain_canonical_row_bytes = 312;

class terrain_admission {
  public:
    explicit terrain_admission(terrain_allowance limits) noexcept
        : limits_(limits), bytes_(limits.existing_bytes), peak_(bytes_), faces_(limits.existing_faces) {}

    void reserve(std::uint64_t bytes) {
        check("MaxPreparedBytes", bytes_, bytes, limits_.bytes);
        bytes_ += bytes;
        peak_ = std::max(peak_, bytes_);
    }

    void compilation(std::uint64_t faces) {
        if (faces > max_count / 1280)
            reject(refusal(refusal_reason::work_capacity_exceeded)
                       .budget("MaxPreparedBytes")
                       .limit(static_cast<std::int64_t>(std::min(limits_.bytes, max_count))));
        const auto bytes = faces * 1280;
        check("MaxPreparedBytes", bytes_, bytes, limits_.bytes);
        check("MaxPreparedFaces", faces_, faces, limits_.faces);
        reserve(bytes);
        faces_ += faces;
    }

    void complete(std::uint64_t start, std::uint64_t bytes) {
        if (bytes > bytes_ - start)
            reserve(bytes - (bytes_ - start));
        bytes_ = start + bytes;
    }

    void release(std::uint64_t bytes) noexcept { bytes_ -= bytes; }
    [[nodiscard]] std::uint64_t bytes() const noexcept { return bytes_; }
    [[nodiscard]] std::uint64_t peak() const noexcept { return peak_; }
    [[nodiscard]] std::uint64_t faces() const noexcept { return faces_; }

  private:
    static constexpr auto max_count = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());

    static void check(std::string_view budget, std::uint64_t used, std::uint64_t amount, std::uint64_t limit) {
        const auto usable = std::min(limit, max_count);
        if (used <= usable && amount <= usable - used)
            return;
        auto error =
            refusal(refusal_reason::work_capacity_exceeded).budget(budget).limit(static_cast<std::int64_t>(usable));
        if (used <= max_count && amount <= max_count - used)
            error.actual_count(static_cast<std::int64_t>(used + amount));
        reject(error);
    }

    terrain_allowance limits_;
    std::uint64_t bytes_;
    std::uint64_t peak_;
    std::uint64_t faces_;
};

template <typename T, typename... Extra>
T terrain_value(std::variant<T, refusal, Extra...> result, const refusal& geometry) {
    if (auto* value = std::get_if<T>(&result))
        return std::move(*value);
    if (const auto* failure = std::get_if<refusal>(&result))
        reject(*failure);
    reject(geometry);
}

} // namespace khaoz::worlddata::map
