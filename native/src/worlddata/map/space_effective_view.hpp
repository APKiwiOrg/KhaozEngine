#pragma once

#include "ground_legacy.hpp"
#include "surface_pages.hpp"

#include <concepts>
#include <cstdint>
#include <iterator>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_frame {
    std::int16_t x = 0;
    std::int16_t z = 0;

    bool operator==(const membership_frame&) const noexcept = default;
};

struct membership_frame_point {
    membership_frame frame;
    float x;
    float y;
    float z;
};

struct space_refinement_limits {
    std::int32_t source_faces_per_bound = 16384;
    std::int32_t pair_checks = 65536;
    std::int32_t faces = 32768;
    std::int32_t vertices = 131072;
    std::int32_t context_patches = 256;
    std::int32_t context_faces = 262144;
};

struct space_query_limits {
    std::int32_t candidate_patches = 256;
    std::int32_t inspected_faces = 4096;
    std::int32_t support_intersections = 64;
    std::int32_t page_reads = 128;
    std::int32_t record_reads = 64;
    std::int32_t record_depth = 8;
    std::optional<space_refinement_limits> refinement;
};

struct space_scope {
    membership_frame frame;
    float_xz minimum{};
    float_xz maximum{};
    std::optional<float> min_y;
    std::optional<float> max_y;
    std::span<const surface_role> roles;
    std::optional<std::span<const std::string_view>> space_ids;
    space_query_limits limits;
};

struct space_pose {
    double x;
    double y;
    double z;
    double yaw_radians;
    double scale;
};

class space_domain_tags {
  public:
    space_domain_tags() noexcept = default;

    template <typename Rows>
        requires std::constructible_from<std::span<const std::string_view>, const Rows&>
    space_domain_tags(const Rows& rows) noexcept : rows_(std::span<const std::string_view>(rows)) {}

    explicit space_domain_tags(std::span<const std::optional<std::string>> rows) noexcept : rows_(rows) {}

    [[nodiscard]] bool borrowed() const noexcept {
        return std::holds_alternative<std::span<const std::optional<std::string>>>(rows_);
    }
    [[nodiscard]] std::size_t size() const noexcept {
        if (const auto* owned = std::get_if<std::span<const std::string_view>>(&rows_))
            return owned->size();
        return std::get_if<std::span<const std::optional<std::string>>>(&rows_)->size();
    }
    [[nodiscard]] bool empty() const noexcept { return size() == 0; }
    [[nodiscard]] std::string_view operator[](std::size_t at) const noexcept {
        if (const auto* owned = std::get_if<std::span<const std::string_view>>(&rows_))
            return (*owned)[at];
        const auto& value = (*std::get_if<std::span<const std::optional<std::string>>>(&rows_))[at];
        return value ? std::string_view(*value) : std::string_view{};
    }

    struct iterator {
        using value_type = std::string_view;
        using difference_type = std::ptrdiff_t;
        using iterator_concept = std::forward_iterator_tag;

        const space_domain_tags* tags = nullptr;
        std::size_t at = 0;

        [[nodiscard]] std::string_view operator*() const noexcept { return (*tags)[at]; }
        iterator& operator++() noexcept {
            ++at;
            return *this;
        }
        iterator operator++(int) noexcept {
            auto copy = *this;
            ++*this;
            return copy;
        }
        bool operator==(const iterator&) const noexcept = default;
    };
    [[nodiscard]] iterator begin() const noexcept { return {this, 0}; }
    [[nodiscard]] iterator end() const noexcept { return {this, size()}; }

  private:
    std::variant<std::span<const std::string_view>, std::span<const std::optional<std::string>>> rows_;
};

struct space_indoor_span {
    std::string_view id;
    record_ref parent_space;
    std::int32_t lower_offset_units;
    std::int32_t upper_offset_units;
    space_domain_tags domain_tags;
};

struct effective_surface {
    ground_surface ground;
    std::optional<space_indoor_span> indoor;
    std::optional<space_pose> pose;
    std::optional<std::string_view> paint_target{};
    std::string_view semantic_digest{};
};

enum class space_acquire_status : std::uint8_t { complete, incomplete, capacity_exceeded, not_representable };

struct space_patch_read {
    patch_key_view key;
    surface_patch_status status;
    const surface_patch* payload = nullptr;
    std::string_view digest;
    /// The window does not meet the patch. It gives heights and paint, and only the records that the window lists.
    bool aside = false;
};

struct space_empty_range {
    std::string_view surface_id;
    surface_slot_rect slots;
};

struct space_unavailable {
    std::string_view what;
    patch_key_view key;
    surface_patch_status status;
};

struct space_record_read {
    record_ref reference;
    std::optional<space_pose> pose;
};

struct space_read_witness {
    std::string_view snapshot_id;
    std::string_view scoped_digest;
    membership_frame frame;
    std::int32_t query_policy_version = 1;
    bool complete = false;
};

struct space_storey {
    std::string_view id;
    std::optional<std::string_view> instance;
    std::int32_t version;
};

struct space_roof_link {
    std::string_view roof;
    std::span<const std::string_view> groups;
    float above_y;
};

struct space_building_intent {
    std::span<const space_storey> storeys;
    std::span<const std::string_view> roof_ids;
    std::span<const std::string_view> roof_group_ids;
    std::span<const space_roof_link> roof_links;
};

struct space_lookup_patch {
    surface_patch_status status = surface_patch_status::unloaded;
    const surface_patch* payload = nullptr;
};

[[nodiscard]] std::string_view record_type_name(const record_payload& payload) noexcept;

struct space_lookup_record {
    surface_patch_status status;
    const topology_record* record;
};

struct space_indexed_record {
    patch_key_view anchor;
    const topology_record* record;
};

[[nodiscard]] int compare_record_ref(record_ref a, record_ref b) noexcept;

/// Borrowed immutable acquisition. Reads are in patch-key order, and records retain witness order.
struct map_effective_view {
    space_scope scope;
    std::span<const effective_surface> surfaces;
    std::span<const space_patch_read> reads;
    std::span<const space_empty_range> known_empty;
    std::span<const space_unavailable> unavailable;
    std::span<const space_record_read> records;
    std::string_view scope_digest;
    space_read_witness witness;
    space_acquire_status status = space_acquire_status::complete;
    bool has_effective_context = false;
    bool lists_every_surface = false;
    space_building_intent building;
    std::optional<std::span<const space_indexed_record>> record_index;
    std::span<const std::size_t> witness_by_id{};
    std::span<const std::size_t> surfaces_by_id{};

    [[nodiscard]] const space_record_read* record_witness(std::string_view id) const noexcept;
    [[nodiscard]] const effective_surface* surface(std::string_view id) const noexcept;
    [[nodiscard]] const space_patch_read* read(patch_key_view key) const noexcept;
    [[nodiscard]] space_lookup_patch patch(patch_key_view key) const noexcept;
    /// True when the complete acquisition of a role without a limit of height or space never read a patch at the key.
    [[nodiscard]] bool has_no_patch_in_window(patch_key_view key, std::uint8_t role) const noexcept;
    [[nodiscard]] space_lookup_record record(record_ref reference) const noexcept;
    /// True when the window holds this record of a read patch.
    [[nodiscard]] bool holds(const space_patch_read& read, std::string_view record_id) const noexcept;
};

/// The ranks of the surfaces of a view by id, the first of equal ids in front.
[[nodiscard]] std::vector<std::size_t> order_surfaces(const map_effective_view& view);
[[nodiscard]] const effective_surface* find_surface(std::span<const effective_surface> surfaces,
                                                    std::span<const std::size_t> by_id, std::string_view id) noexcept;

} // namespace khaoz::worlddata::map
