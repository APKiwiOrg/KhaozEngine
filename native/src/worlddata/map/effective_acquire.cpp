#include "effective_acquire.hpp"

#include "acquisition_window.hpp"
#include "effective_bound_slots.hpp"
#include "effective_source_geometry.hpp"
#include "refusal_error.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

class posed_window final : public acquisition_window {
  public:
    posed_window(acquisition_identity expected, std::span<const effective_record_pose> poses,
                 std::span<const space_storey> storeys, effective_patch_rows patches, std::int32_t page_reads) noexcept
        : expected_(expected), poses_(poses), storeys_(storeys), patches_(patches), bound_checks_(page_reads) {}

    void validate_identity(acquisition_identity actual) const override {
        if (actual.snapshot != expected_.snapshot)
            reject(refusal(refusal_reason::acquisition_contract_mismatch)
                       .field_path("SnapshotId")
                       .expected_snapshot(expected_.snapshot)
                       .actual_snapshot(actual.snapshot));
        if (actual.root != expected_.root)
            reject(refusal(refusal_reason::acquisition_contract_mismatch)
                       .field_path("RootSha256")
                       .expected_hash(expected_.root)
                       .actual_hash(actual.root));
    }

    std::vector<patch_key_view> bounds(const space_scope& scope, const acquisition_facts& facts,
                                       const acquisition_keys& reserved,
                                       const bound_surface_lookup& surface) const override {
        return collect_effective_bound_slots(scope, facts, reserved, surface, bound_checks_);
    }

    void publish(map_effective_view& view) const noexcept override { view.has_effective_context = true; }
    std::span<const space_storey> storeys() const noexcept override { return storeys_; }

    std::optional<space_pose> record_pose(std::string_view id) const noexcept override {
        return effective_record_transform(poses_, id);
    }

    const held_record_ids* held(patch_key_view key) const noexcept override {
        const auto* row = row_of(key);
        return row ? row->held : nullptr;
    }

    bool holds_whole(patch_key_view key) const noexcept override {
        if (!patches_.of_scene)
            return true;
        const auto* row = row_of(key);
        return row && !row->held;
    }

    bool holds(const record_ref& reference) const noexcept override {
        const auto* row = row_of(reference.anchor);
        return !patches_.of_scene || (row != nullptr && record_counts(row->held, reference.id));
    }

  private:
    const effective_patch_input* row_of(patch_key_view key) const noexcept {
        const auto at = std::ranges::lower_bound(patches_.rows, key, surface_detail::key_less{},
                                                 [](const auto& row) { return row.patch->data().key; });
        return at != patches_.rows.end() && at->patch->data().key == key ? &*at : nullptr;
    }

    acquisition_identity expected_;
    std::span<const effective_record_pose> poses_;
    std::span<const space_storey> storeys_;
    effective_patch_rows patches_;
    mutable surface_page_budget bound_checks_;
};

template <typename Source>
scoped_acquisition_result acquire(const Source& source, const acquisition_request& request,
                                  const effective_session_options& options) noexcept {
    auto session = source.open(request.scope, options);
    if (auto* opened = std::get_if<std::unique_ptr<acquisition_source>>(&session)) {
        const auto digest = source.root_sha256();
        auto effective = request;
        if (effective.asset_sha256.empty())
            effective.asset_sha256 = std::span(&digest, 1);
        return acquire_effective(**opened, effective, {source.snapshot_id(), digest}, source.record_poses(),
                                 source.storeys(), source.patches());
    }
    if (auto* refused = std::get_if<refusal>(&session))
        return std::move(*refused);
    return refusal(refusal_reason::geometry_not_representable).operation("LocalScope");
}

} // namespace

scoped_acquisition_result acquire_effective(const effective_source& source, const acquisition_request& request,
                                            const effective_session_options& options) noexcept {
    return acquire(source, request, options);
}

scoped_acquisition_result acquire_effective(const composed_source& source, const acquisition_request& request,
                                            const effective_session_options& options) noexcept {
    return acquire(source, request, options);
}

scoped_acquisition_result acquire_effective(acquisition_source& session, const acquisition_request& request,
                                            acquisition_identity expected, std::span<const effective_record_pose> poses,
                                            std::span<const space_storey> storeys,
                                            effective_patch_rows patches) noexcept {
    auto effective = request;
    if (request.query_policy_version >= 1 && request.build_policy_version >= 1) {
        effective.query_policy_version = 2;
        effective.build_policy_version = 2;
    }
    return scoped_acquisition::acquire_window(
        session, effective, posed_window(expected, poses, storeys, patches, request.scope.limits.page_reads));
}

} // namespace khaoz::worlddata::map
