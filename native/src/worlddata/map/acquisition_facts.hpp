#pragma once

#include "space_effective_view.hpp"
#include "surface_session.hpp"

#include <map>
#include <set>

namespace khaoz::worlddata::map {

struct acquisition_record_order {
    bool operator()(record_ref a, record_ref b) const noexcept { return compare_record_ref(a, b) < 0; }
};

using acquisition_keys = std::set<patch_key_view, surface_detail::key_less>;

struct acquired_patch : patch_answer {
    /// The window does not meet the patch. It was read for a record, for heights or for a bound.
    bool aside = false;
};

class acquisition_window;

class acquisition_facts {
  public:
    [[nodiscard]] std::string_view text(std::string_view value);
    [[nodiscard]] patch_key_view key(patch_key_view value);
    [[nodiscard]] record_ref reference(record_ref value);
    [[nodiscard]] const effective_surface* surface(std::string_view id) const noexcept;
    void add_surface(const effective_surface& value, bool borrowed_tags = false);
    /// No window asks for the other patches of a surface that is added from now on.
    void stop_searching_floors() noexcept { searches_floors_ = false; }
    void read(patch_answer answer, bool digest_vouched);
    /// Takes a record of a read patch into the window. False when the window holds it already.
    bool give(record_ref value);
    void set_aside(patch_key_view anchor, bool aside);
    void empty(std::string_view id, surface_slot_rect slots);
    void unavailable(std::string_view what, patch_key_view anchor, surface_patch_status status);
    [[nodiscard]] const acquired_patch* read_at(patch_key_view anchor) const noexcept;
    [[nodiscard]] std::shared_ptr<const surface_patch> patch_owner(patch_key_view key) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
    [[nodiscard]] std::uint64_t excluded_bytes() const noexcept;
    [[nodiscard]] bool has_record(record_ref value) const noexcept;
    /// A record of a read patch, also when the window does not hold it.
    [[nodiscard]] const topology_record* stored(record_ref value) const noexcept;
    [[nodiscard]] bool complete() const noexcept { return unavailable_.empty() && !search_ended_early_; }
    /// Keeps the word of a source that did not find everything, also when it names nothing that is unavailable.
    void end_search_early() noexcept { search_ended_early_ = true; }
    [[nodiscard]] const auto& footprints() const noexcept { return footprints_; }
    [[nodiscard]] const auto& acquired_reads() const noexcept { return reads_; }
    /// In the order of their ids, as the managed facts keep them.
    [[nodiscard]] const auto& captured_surfaces() const noexcept { return surfaces_; }
    [[nodiscard]] acquisition_keys empty_reservations(const acquisition_keys& reservations) const;
    void publish(map_effective_view& view, const acquisition_window& window);

  private:
    struct empty_order {
        bool operator()(const space_empty_range& a, const space_empty_range& b) const noexcept;
    };
    struct unavailable_order {
        bool operator()(const space_unavailable& a, const space_unavailable& b) const noexcept;
    };

    struct record_row {
        patch_key_view anchor;
        const topology_record* record;
        bool held;
    };

    [[nodiscard]] const record_row* row_of(record_ref value) const noexcept;

    struct captured_surface {
        effective_surface row;
        std::vector<std::string_view> tags;
        bool searched = true;
    };

    std::set<std::string, ordinal_less> strings_;
    std::map<std::string_view, captured_surface, ordinal_less> surfaces_;
    std::map<patch_key_view, acquired_patch, surface_detail::key_less> reads_;
    std::map<std::string_view, record_row, ordinal_less> record_ids_;
    std::map<std::string_view, const space_footprint*, ordinal_less> footprints_;
    std::set<space_empty_range, empty_order> empty_;
    std::set<space_unavailable, unavailable_order> unavailable_;
    std::vector<effective_surface> surface_rows_;
    std::vector<std::string_view> tag_rows_;
    std::vector<space_patch_read> read_rows_;
    std::vector<std::shared_ptr<const surface_patch>> patch_owners_;
    std::vector<space_empty_range> empty_rows_;
    std::vector<space_unavailable> unavailable_rows_;
    std::vector<space_record_read> record_rows_;
    bool search_ended_early_ = false;
    bool searches_floors_ = true;
};

} // namespace khaoz::worlddata::map
