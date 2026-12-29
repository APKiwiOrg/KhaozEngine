#pragma once

#include "ground_shape.hpp"
#include "membership_byte_request.hpp"
#include "membership_byte_sizes.hpp"
#include "space_effective_view.hpp"
#include "space_refusal.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

enum class membership_prepare_status : std::uint8_t {
    complete,
    invalid,
    capacity_exceeded,
    not_representable,
};

struct membership_face_capacity {
    std::uint64_t asked;
    std::uint64_t used;
    std::uint64_t limit;
};

struct membership_prepare_failure : refused_status<membership_prepare_status> {
    membership_prepare_failure(membership_prepare_status status, std::optional<space_refusal> reason = {},
                               std::optional<membership_face_capacity> face_capacity = {}) noexcept
        : refused_status(status, std::move(reason)), faces(face_capacity) {}

    std::optional<membership_face_capacity> faces;
};

class membership_face_allowance {
  public:
    explicit membership_face_allowance(std::uint64_t limit) noexcept : limit_(limit) {}

    [[nodiscard]] std::optional<membership_prepare_failure> reserve(std::uint64_t asked) noexcept {
        if (asked > limit_ - used_)
            return membership_prepare_failure{
                membership_prepare_status::capacity_exceeded, {}, membership_face_capacity{asked, used_, limit_}};
        used_ += asked;
        return std::nullopt;
    }

  private:
    std::uint64_t limit_;
    std::uint64_t used_ = 0;
};

struct membership_cell_demand {
    std::size_t read;
    std::int32_t slot;

    auto operator<=>(const membership_cell_demand&) const noexcept = default;

    [[nodiscard]] bool valid_for(const map_effective_view& view) const noexcept {
        return read < view.reads.size() && slot >= 0 && slot < 4096;
    }
};

struct membership_bound_demand {
    const topology_record* footprint;
    std::array<std::vector<membership_cell_demand>, 2> cells;
};

struct membership_patch_demand {
    cell_mask cells;
    std::unique_ptr<cell_mask> portal_slots;
    std::size_t chart_faces = 0;
};

/// The cells asked for in each touched patch, in the order of the reads. An untouched read takes no memory.
class membership_patch_demands {
    using table = std::map<std::size_t, membership_patch_demand>;

  public:
    using iterator = table::iterator;
    using const_iterator = table::const_iterator;

    static constexpr std::size_t row_bytes =
        membership_byte_sizes::rank + membership_byte_sizes::patch_demand + membership_byte_sizes::tree_links;
    /// MSVC gives an empty tree a node of its own.
    static constexpr std::size_t table_bytes = row_bytes + membership_byte_sizes::tree_head;

    [[nodiscard]] membership_patch_demand* touch(std::size_t read, std::size_t& remaining,
                                                 membership_byte_refusal* refusal);
    /// Frees the row and gives its bytes back.
    [[nodiscard]] iterator release(iterator row, std::size_t& remaining);
    void release_all(std::size_t& remaining) noexcept;

    [[nodiscard]] iterator begin() noexcept { return rows_ ? rows_->begin() : iterator{}; }
    [[nodiscard]] iterator end() noexcept { return rows_ ? rows_->end() : iterator{}; }
    [[nodiscard]] const_iterator begin() const noexcept { return rows_ ? rows_->cbegin() : const_iterator{}; }
    [[nodiscard]] const_iterator end() const noexcept { return rows_ ? rows_->cend() : const_iterator{}; }
    [[nodiscard]] std::size_t size() const noexcept { return rows_ ? rows_->size() : 0; }
    [[nodiscard]] std::size_t bytes() const noexcept { return rows_ ? table_bytes + rows_->size() * row_bytes : 0; }

  private:
    std::unique_ptr<table> rows_;
};

struct record_reference_less {
    bool operator()(record_ref a, record_ref b) const noexcept { return compare_record_ref(a, b) < 0; }
};

class portal_prism_spaces {
  public:
    [[nodiscard]] static std::size_t count(std::span<const topology_record* const> records) noexcept;
    void build(std::span<const topology_record* const> records);
    [[nodiscard]] bool contains_endpoint(const cave_portal& portal) const noexcept;
    [[nodiscard]] std::size_t bytes() const noexcept { return ids_.size() * membership_byte_sizes::id; }

  private:
    std::vector<std::string_view> ids_;
};

struct membership_demands {
    membership_patch_demands patches;
    std::vector<membership_bound_demand> bounds;
    portal_prism_spaces prisms;
    std::size_t cells = 0;
    std::size_t associations = 0;
    std::size_t extra_faces = 0;

    [[nodiscard]] std::size_t retained_bytes() const noexcept {
        return patches.bytes() + bounds.size() * membership_byte_sizes::bound_demand +
               associations * membership_byte_sizes::cell_demand + prisms.bytes();
    }
};

using membership_demand_result = std::variant<membership_demands, membership_prepare_failure>;

struct membership_demand_counts {
    std::size_t unique_target_slots = 0;
    std::size_t footprint_target_slots = 0;
    std::size_t indoor_target_slots = 0;
    std::size_t portal_target_slots = 0;
    std::size_t face_free_target_slots = 0;
    std::size_t physical_faces = 0;
    std::size_t span_faces = 0;
    std::size_t chart_faces = 0;
    std::size_t bound_associations = 0;
    std::size_t resolved_bands = 0;
};

[[nodiscard]] bool certified_membership_range(const fp::FpScope& scope, const effective_surface& surface) noexcept;

[[nodiscard]] membership_demand_result plan_membership_demands(const map_effective_view& view,
                                                               std::span<const topology_record* const> records,
                                                               std::size_t byte_limit,
                                                               membership_demand_counts* counts = nullptr,
                                                               membership_byte_refusal* byte_refusal = nullptr);

} // namespace khaoz::worlddata::map
