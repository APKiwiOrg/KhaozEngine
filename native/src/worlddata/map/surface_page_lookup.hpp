#pragma once

#include "surface_pages.hpp"

#include <cstddef>
#include <functional>
#include <map>

namespace khaoz::worlddata::map {

class surface_page_budget {
  public:
    explicit surface_page_budget(std::int32_t limit) noexcept : limit_(limit) {}

    [[nodiscard]] static std::int64_t ceiling(std::int32_t limit) noexcept {
        return 1 + 4LL * max_surface_page_entries * limit;
    }

    [[nodiscard]] std::optional<refusal> before_metadata(std::size_t count = 1) noexcept;
    [[nodiscard]] std::optional<refusal> before_visit() noexcept;
    [[nodiscard]] std::optional<refusal> before_range() noexcept;
    [[nodiscard]] std::optional<refusal> before_read() noexcept;

    [[nodiscard]] std::int64_t metadata() const noexcept { return metadata_; }
    [[nodiscard]] std::int64_t visits() const noexcept { return visits_; }
    [[nodiscard]] std::int64_t ranges() const noexcept { return ranges_; }
    [[nodiscard]] std::int64_t attempts() const noexcept { return attempts_; }

  private:
    std::int32_t limit_;
    std::int64_t metadata_ = 0;
    std::int64_t visits_ = 0;
    std::int64_t ranges_ = 0;
    std::int64_t attempts_ = 0;
};

using covering_surface_page = std::function<std::optional<refusal>(const directory_page_ref&)>;

namespace surface_detail {

class page_lookup {
  public:
    void build(std::span<const directory_page_ref> sorted);
    [[nodiscard]] std::optional<refusal> covering(std::span<const directory_page_ref> sorted, std::string_view surface,
                                                  surface_slot_rect slots, surface_page_budget* budget,
                                                  const covering_surface_page& visitor) const;
    [[nodiscard]] const directory_page_ref* containing(std::span<const directory_page_ref> sorted,
                                                       patch_key_view key) const noexcept;

  private:
    struct cell {
        surface_slot_rect bounds{};
        std::size_t left;
        std::size_t right;
        bool leaf;
    };

    std::size_t build_node(std::span<const directory_page_ref> refs, std::span<std::size_t> order, bool by_x,
                           std::size_t& next_node);
    [[nodiscard]] std::optional<refusal> visit(std::span<const directory_page_ref> refs, std::size_t index,
                                               surface_slot_rect slots, surface_page_budget* budget,
                                               const covering_surface_page& visitor) const;
    [[nodiscard]] const directory_page_ref* find_point(std::span<const directory_page_ref> refs, std::size_t index,
                                                       patch_key_view key) const noexcept;

    std::map<std::string, std::size_t, ordinal_less> roots_;
    std::vector<cell> nodes_;
};

} // namespace surface_detail
} // namespace khaoz::worlddata::map
