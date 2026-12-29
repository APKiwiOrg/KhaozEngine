#pragma once

#include "space_effective_view.hpp"

#include <cstdint>
#include <new>
#include <optional>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {

enum class membership_status : std::uint8_t {
    resolved,
    outside,
    missing_geometry,
    ambiguous,
    capacity_exceeded,
    not_representable,
    invalid,
    context_unprepared,
};

enum class space_refinement_status : std::uint8_t {
    complete,
    capacity_exceeded,
    not_representable,
    invalid,
    missing_geometry,
};

struct space_refusal {
    explicit space_refusal(refusal_reason reason) noexcept : detail(reason) {}

    refusal detail;
    std::optional<surface_patch_status> patch_status;
    std::optional<std::string_view> space_id;
    std::optional<std::string_view> related_record_id;
    std::optional<std::string_view> expected_record_type;
    std::optional<space_refinement_status> refinement_status;
    bool arithmetic_cause = false;
};

/// The status of an answer and the refusal behind it, which change only together. A refusal that found no memory, also
/// for its own copy, makes every status a full capacity.
template <typename Status> class refused_status {
  public:
    refused_status(Status status, std::optional<space_refusal> reason = {}) noexcept
        : status_(status), reason_(std::move(reason)) {
        if (out_of_memory())
            status_ = Status::capacity_exceeded;
    }
    refused_status(const refused_status& other) noexcept : refused_status(other.status_, other.reason_) {}
    refused_status(refused_status&&) noexcept = default;
    refused_status& operator=(const refused_status& other) noexcept {
        if (this != &other)
            *this = refused_status(other);
        return *this;
    }
    refused_status& operator=(refused_status&&) noexcept = default;
    ~refused_status() = default;

    [[nodiscard]] Status status() const noexcept { return status_; }
    [[nodiscard]] const std::optional<space_refusal>& reason() const noexcept { return reason_; }
    [[nodiscard]] bool out_of_memory() const noexcept {
        return reason_ && reason_->detail.reason == refusal_reason::out_of_memory;
    }
    void settle(Status status, std::optional<space_refusal> reason = {}) noexcept {
        *this = refused_status(status, std::move(reason));
    }

  private:
    Status status_;
    std::optional<space_refusal> reason_;
};

/// Ends a question when a part of it ran out of memory, before anything is made of that part's answer.
inline void require_memory(const std::optional<space_refusal>& reason) {
    if (reason && reason->detail.reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
}
template <typename Status> void require_memory(const refused_status<Status>& answer) {
    require_memory(answer.reason());
}

[[nodiscard]] bool geometry_invalid(const space_refusal& error) noexcept;
[[nodiscard]] bool geometry_missing(const space_refusal& error) noexcept;
[[nodiscard]] membership_status project_membership_refusal(const space_refusal& error) noexcept;

} // namespace khaoz::worlddata::map
