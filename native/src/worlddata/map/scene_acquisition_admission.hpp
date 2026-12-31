#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {

struct patch_key_view;
struct refusal;

struct scene_acquisition_limits;
class map_root;
class surface_patch;

/// What MapSceneAdmission counts against the foliage context ceilings.
struct scene_foliage_discovery_work {
    std::uint64_t source_bytes{};
    std::uint64_t chunks{};
    std::uint64_t placements{};
    std::uint64_t patches{};
    std::uint64_t paint_targets{};
};

struct scene_admission_counts {
    std::int32_t patch_scopes;
    std::uint64_t prepared_faces;
    std::size_t selected_resources;
    std::uint64_t transient_bytes;
    std::uint64_t retained_bytes;
    std::uint64_t peak_bytes;
    scene_foliage_discovery_work foliage{};
};

/// One caller's cumulative scene work and the inventory of the snapshots it still holds.
class scene_acquisition_admission {
    struct state;

  public:
    class workspace;

    class optional_workspace {
      public:
        optional_workspace(scene_acquisition_admission& admission, void* owner, void (*discard)(void*) noexcept);
        optional_workspace(const optional_workspace&) = delete;
        optional_workspace& operator=(const optional_workspace&) = delete;
        ~optional_workspace();

        [[nodiscard]] bool try_reserve(std::uint64_t bytes);
        [[nodiscard]] std::uint64_t bytes() const;
        void release(std::uint64_t bytes) noexcept;

      private:
        friend class workspace;
        friend class scene_acquisition_admission;
        void revoke() noexcept;

        std::shared_ptr<state> control_;
        void* owner_;
        void (*discard_)(void*) noexcept;
    };

    class retention {
      public:
        retention(const retention&) = delete;
        retention& operator=(const retention&) = delete;
        ~retention();
        [[nodiscard]] std::uint64_t bytes() const noexcept { return bytes_; }

      private:
        friend class workspace;
        friend class scene_acquisition_admission;
        explicit retention(std::shared_ptr<state> control) : control_(std::move(control)) {}

        std::shared_ptr<state> control_;
        std::uint64_t bytes_ = 0;
        const surface_patch* patch_ = nullptr;
    };

    struct patch_hold {
        std::shared_ptr<const retention> ownership;
        std::uint64_t charged_bytes = 0;
    };

    class workspace {
      public:
        workspace(workspace&& other) noexcept;
        workspace(const workspace&) = delete;
        workspace& operator=(const workspace&) = delete;
        ~workspace();

        void reserve(std::uint64_t bytes);
        void reserve_compilation(std::uint64_t faces, std::uint64_t bytes);
        void release(std::uint64_t bytes) noexcept;
        void keep(std::uint64_t bytes);
        void transfer_to(workspace& destination, std::uint64_t bytes) noexcept;
        [[nodiscard]] workspace subscope() const { return workspace(control_); }
        [[nodiscard]] std::uint64_t bytes() const noexcept { return held_; }
        [[nodiscard]] std::shared_ptr<const retention> publish(std::uint64_t bytes);

      private:
        friend class scene_acquisition_admission;
        explicit workspace(std::shared_ptr<state> control) : control_(std::move(control)) {}

        struct demand {
            std::uint64_t bytes;
            std::uint64_t faces;
        };
        void charge(demand more);
        std::shared_ptr<state> control_;
        std::uint64_t held_ = 0;
    };

    explicit scene_acquisition_admission(const scene_acquisition_limits& limits);
    scene_acquisition_admission(const scene_acquisition_admission&) = delete;
    scene_acquisition_admission& operator=(const scene_acquisition_admission&) = delete;

    void before_scope();
    struct plant_chunk_work {
        std::int32_t scopes;
        std::uint64_t faces;
    };
    /// Counts scopes that were left when the chunk began, and faces that the ledger may refuse, which stay uncounted.
    [[nodiscard]] std::optional<refusal> count_work(plant_chunk_work done) noexcept;
    void before_resource(std::string_view kind, std::string_view id);
    /// Keeps the counts without the names. Nothing may be selected after it.
    void forget_names() noexcept;
    void before_patch(patch_key_view key);
    /// Counts a target once over all acquisitions.
    void before_paint_target(std::string_view id);
    /// Refuses source bytes over the context ceiling. record_source counts them once they are admitted.
    void require_source(std::uint64_t bytes) const;
    void record_source(std::uint64_t bytes);
    [[nodiscard]] patch_hold retain_patch(const map_root& root, const surface_patch& patch);
    [[nodiscard]] workspace begin() const;
    [[nodiscard]] scene_admission_counts counts() const;
    [[nodiscard]] std::uint64_t peak_transient_bytes() const;
    [[nodiscard]] bool can_reserve(std::uint64_t bytes) const;
    [[nodiscard]] const scene_acquisition_limits& limits() const noexcept;

  private:
    std::shared_ptr<state> control_;
};

} // namespace khaoz::worlddata::map
