#pragma once

#include "prefab_records.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

class prefab_path_text {
  public:
    [[nodiscard]] std::string_view view() const& noexcept { return {bytes_.data(), size_}; }
    std::string_view view() const&& = delete;

  private:
    friend class prefab_path;
    std::array<char, 192> bytes_{};
    std::size_t size_ = 0;
};

/// At most three indexed lists nest: patches, their records, and one list inside a record.
class prefab_path {
  public:
    explicit prefab_path(std::string_view root = {}) noexcept : root_(root) {}
    [[nodiscard]] prefab_path at(std::string_view list, std::size_t index) const noexcept;
    [[nodiscard]] prefab_path field(std::string_view name, std::string_view member = {}) const noexcept;
    [[nodiscard]] prefab_path with_member(std::string_view name) const noexcept {
        auto result = *this;
        result.member_ = name;
        return result;
    }
    [[nodiscard]] prefab_path_text text() const noexcept;

  private:
    struct item {
        std::string_view list;
        std::size_t index;
    };
    std::string_view root_;
    std::array<item, 3> items_{};
    std::size_t count_ = 0;
    std::string_view field_;
    std::string_view member_;
};

enum class prefab_occurrence_role : std::uint8_t {
    record_id,
    record_anchor,
    surface_text,
    patch_key,
    vertex,
    space_text,
    medium,
};

struct prefab_occurrence {
    prefab_path path;
    std::string_view kind;
    std::string_view id;
    prefab_occurrence_role role;
    std::optional<record_ref> record{};
    std::optional<patch_key_view> patch{};
    bool space = false;
};

/// The occurrence and its text views are borrowed for the callback. A callback may stop the walk with a refusal.
struct prefab_occurrence_visitor {
    void* context;
    std::optional<refusal> (*visit)(void*, const prefab_occurrence&) noexcept;
};

/// These positions have no scope until slot binding. Any explicit scopes are visited separately as annotations.
[[nodiscard]] std::optional<refusal> walk_prefab_child(const prefab_child& child,
                                                       prefab_occurrence_visitor visitor) noexcept;
[[nodiscard]] std::optional<refusal> walk_prefab_support(std::span<const prefab_surface> surfaces,
                                                         std::span<const surface_patch> patches,
                                                         const std::optional<record_ref>& space,
                                                         prefab_occurrence_visitor visitor) noexcept;

/// The names in the ground of a map. The record is null for a name of the patch itself.
struct ground_name_visitor {
    void* context;
    std::optional<refusal> (*visit)(void*, const topology_record*, const prefab_occurrence&) noexcept;
};
[[nodiscard]] std::optional<refusal> walk_ground_patch(const surface_patch& patch,
                                                       ground_name_visitor visitor) noexcept;

struct prefab_annotation_visitor {
    void* context;
    void (*visit)(void*, const prefab_reference&) noexcept;
};

void walk_prefab_annotations(const prefab_child& child, prefab_annotation_visitor visitor) noexcept;

} // namespace khaoz::worlddata::map
