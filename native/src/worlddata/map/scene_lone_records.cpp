#include "scene_lone_records.hpp"

#include "acquisition_window.hpp"
#include "answer_errors.hpp"
#include "lattice_answer.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"
#include "scene_reach.hpp"
#include "surface_scope.hpp"

#include <algorithm>
#include <memory>
#include <string>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

bool before(const record_ref& a, const record_ref& b) noexcept { return compare_record_ref(a, b) < 0; }

/// Takes the records of a list and the rings of the rooms that they name, and looks at no other record.
class listed_window final : public acquisition_window {
  public:
    explicit listed_window(std::span<const record_ref> records) noexcept : records_(records) {}

    /// The scene asks for the floors and the ceilings of every footprint that it reads.
    std::vector<patch_key_view> bounds(const space_scope&, const acquisition_facts&, const acquisition_keys&,
                                       const bound_surface_lookup&) const override {
        return {};
    }
    std::optional<bool> lies_over(const record_ref& reference) const noexcept override {
        return std::ranges::binary_search(records_, reference, before);
    }

  private:
    std::span<const record_ref> records_;
};

/// Reads patches for the records of a list. It searches for nothing, and nothing that it reads is its ground.
class listed_source final : public acquisition_source {
  public:
    listed_source(std::unique_ptr<acquisition_source> ground, const scene_native_ground& scene,
                  std::vector<surface_incident_record> records, std::string digest) noexcept
        : ground_(std::move(ground)), scene_(scene), records_(std::move(records)), scope_digest_(std::move(digest)) {}

    std::string_view snapshot_id() const noexcept override { return ground_->snapshot_id(); }
    std::string_view root_sha256() const noexcept override { return ground_->root_sha256(); }
    acquisition_observation<acquisition_discovery> find() noexcept override {
        return {acquisition_discovery{{}, snapshot_id(), scope_digest_}, 0};
    }
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override { return ground_->read(key); }
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override {
        try {
            auto found = lattice_value(ground_->surface(id));
            if (found)
                found->pose = scene_pose(scene_, "Surface", id);
            return found;
        } catch (const refusal_error& error) {
            return error.detail;
        } catch (const not_exact& error) {
            return error.status;
        } catch (const scene_refused& ended) {
            return ended.detail.value_or(refusal(reason::storage_read_changed));
        } catch (...) {
            return refusal(reason::out_of_memory);
        }
    }
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view) noexcept override {
        return std::optional(std::span<const surface_incident_record>{});
    }
    lattice_result<std::span<const surface_incident_record>> over(const membership_rect&) noexcept override {
        return std::span<const surface_incident_record>(records_);
    }
    lattice_result<bool> meets(const surface_patch&) noexcept override { return false; }
    const acquisition_reservations& reserved() const noexcept override { return ground_->reserved(); }
    std::int32_t pages_read() const noexcept override { return ground_->pages_read(); }
    bool vouches_for_patch_digests() const noexcept override { return ground_->vouches_for_patch_digests(); }

  private:
    std::unique_ptr<acquisition_source> ground_;
    const scene_native_ground& scene_;
    std::vector<surface_incident_record> records_;
    std::string scope_digest_;
};

} // namespace

std::optional<scoped_acquisition_result> scene_lone_records::next(const holds& held,
                                                                  scene_acquisition_admission* shared,
                                                                  scene_acquisition_admission::workspace* workspace) {
    while (next_window_ != scene_->windows.size()) {
        const auto& window = scene_->windows[next_window_++];
        auto over = ground_->over(window);
        if (auto* error = std::get_if<refusal>(&over))
            return std::move(*error);
        read_ = lattice_value(std::move(over));
        std::erase_if(read_, held);
        if (read_.empty())
            continue;
        if (workspace)
            workspace->reserve((sizeof(record_ref) + 2 * sizeof(surface_incident_record)) * read_.size());
        std::vector<surface_incident_record> names;
        names.reserve(read_.size());
        for (const auto& record : read_)
            names.push_back({std::string(record.id),
                             {std::string(record.anchor.surface_id), record.anchor.slot_x, record.anchor.slot_z}});
        std::ranges::sort(read_, before);
        const auto scope = scope_around(window, limits_);
        auto digest = scope_digest(scope);
        if (auto* error = std::get_if<refusal>(&digest))
            return std::move(*error);
        auto opened = ground_->open(scope, {.floors = {}, .scene_admission = shared});
        if (auto* error = std::get_if<refusal>(&opened))
            return std::move(*error);
        listed_source source(std::get<std::unique_ptr<acquisition_source>>(std::move(opened)), *scene_,
                             std::move(names), std::get<std::string>(std::move(digest)));
        return scoped_acquisition::acquire_window(
            source, {.scope = scope, .scene_workspace = workspace, .pinned_text = ground_}, listed_window(read_));
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
