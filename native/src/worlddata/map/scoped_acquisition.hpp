#pragma once

#include "scene_acquisition_admission.hpp"
#include "space_effective_view.hpp"
#include "surface_session.hpp"

#include <memory>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

template <typename Answer> struct acquisition_observation {
    lattice_result<Answer> value;
    std::int32_t pages_read;
};

struct acquisition_discovery {
    found_patches found;
    std::string_view snapshot;
    std::string_view scope_digest;
};

using acquisition_reservations = std::set<surface_page_key, surface_detail::key_less>;

/// The questions of one pinned session. Answer views need only survive until the next question.
class acquisition_source {
  public:
    virtual ~acquisition_source() = default;
    [[nodiscard]] virtual std::string_view snapshot_id() const noexcept = 0;
    [[nodiscard]] virtual std::string_view root_sha256() const noexcept = 0;
    [[nodiscard]] virtual acquisition_observation<acquisition_discovery> find() noexcept = 0;
    [[nodiscard]] virtual acquisition_observation<patch_answer> read(patch_key_view key) noexcept = 0;
    [[nodiscard]] virtual lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept = 0;
    [[nodiscard]] virtual lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept = 0;
    /// The records that may lie over a window and that no list of a patch names, until the next question. Only a ring
    /// may be one that does not.
    [[nodiscard]] virtual lattice_result<std::span<const surface_incident_record>>
    over(const membership_rect& window) noexcept {
        static_cast<void>(window);
        return std::span<const surface_incident_record>{};
    }
    /// The records of the stored ground that lie over a window, whatever ground is under them, until this is asked
    /// again. Their names live as long as the source.
    [[nodiscard]] virtual lattice_result<std::span<const record_ref>>
    stored_over(const membership_rect& window) noexcept {
        static_cast<void>(window);
        return std::span<const record_ref>{};
    }
    /// True when the window lies over the patch by the rule of the search, whatever its filters say.
    [[nodiscard]] virtual lattice_result<bool> meets(const surface_patch& patch) noexcept = 0;
    /// Sorted, unique and append-only for the session.
    [[nodiscard]] virtual const acquisition_reservations& reserved() const noexcept = 0;
    [[nodiscard]] virtual std::int32_t pages_read() const noexcept = 0;
    [[nodiscard]] virtual bool vouches_for_patch_digests() const noexcept { return false; }
};

/// The native descriptor copied from the pinned session with its original fields.
[[nodiscard]] lattice_result<std::optional<effective_surface>> native_acquisition_surface(surface_session& session,
                                                                                          std::string_view id) noexcept;

/// The rule of the search for ground that stands on its lattice.
[[nodiscard]] lattice_result<bool> native_patch_meets(surface_session& session, const surface_patch& patch) noexcept;

struct acquisition_identity {
    std::string_view snapshot;
    std::string_view root;
};

struct acquisition_request {
    space_scope scope;
    std::span<const std::string_view> asset_sha256{};
    std::int32_t query_policy_version = 1;
    std::int32_t build_policy_version = 1;
    scene_acquisition_admission::workspace* scene_workspace = nullptr;
    std::shared_ptr<const void> pinned_text{};
    /// The window needs cells and heights alone, so it takes in no record.
    bool ground_alone = false;
};

class acquisition_window;
class scoped_acquisition;
using scoped_acquisition_result = std::variant<std::shared_ptr<const scoped_acquisition>, refusal>;

/// An immutable owner for the scope and every fact in a membership view.
class scoped_acquisition {
  public:
    ~scoped_acquisition();

    [[nodiscard]] static scoped_acquisition_result acquire(surface_session& source,
                                                           const acquisition_request& request) noexcept;
    [[nodiscard]] static scoped_acquisition_result acquire(acquisition_source& source,
                                                           const acquisition_request& request) noexcept;

    [[nodiscard]] static scoped_acquisition_result acquire_window(acquisition_source& source,
                                                                  const acquisition_request& request,
                                                                  const acquisition_window& window) noexcept;

    [[nodiscard]] std::shared_ptr<const surface_patch> patch_owner(patch_key_view key) const noexcept;
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
    [[nodiscard]] std::uint64_t excluded_bytes() const noexcept;

    [[nodiscard]] const map_effective_view& view() const noexcept { return view_; }
    [[nodiscard]] std::int32_t pages_read() const noexcept { return pages_read_; }
    [[nodiscard]] std::int32_t record_reads() const noexcept { return record_reads_; }
    [[nodiscard]] const std::optional<refusal>& capacity() const noexcept { return capacity_; }

  private:
    friend class acquisition_run;

    struct storage;
    explicit scoped_acquisition(const acquisition_request& request);

    std::unique_ptr<storage> data_;
    map_effective_view view_{};
    std::optional<refusal> capacity_;
    std::int32_t pages_read_ = 0;
    std::int32_t record_reads_ = 0;
};

} // namespace khaoz::worlddata::map
