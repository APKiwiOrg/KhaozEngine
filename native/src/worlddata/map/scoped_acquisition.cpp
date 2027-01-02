#include "scoped_acquisition.hpp"

#include "membership_byte_sizes.hpp"

#include "acquisition_facts.hpp"
#include "acquisition_window.hpp"
#include "answer_errors.hpp"
#include "native_bound_slots.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"
#include "window_expansion.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <deque>
#include <iterator>
#include <limits>
#include <type_traits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

[[noreturn]] void stop_at_capacity(refusal error) {
    if (error.reason == reason::out_of_memory)
        reject(error);
    throw limit_reached{std::move(error)};
}

void check_count(std::int64_t requested, std::int32_t limit, std::string_view budget) {
    if (requested > limit)
        stop_at_capacity(refusal(reason::work_capacity_exceeded).budget(budget).actual_count(requested).limit(limit));
}

template <typename T> T answer_of(lattice_result<T> result) {
    if (auto* error = std::get_if<refusal>(&result)) {
        if (error->reason == reason::work_capacity_exceeded)
            stop_at_capacity(std::move(*error));
        reject(*error);
    }
    if (const auto* exact = std::get_if<exact_status>(&result))
        require(*exact);
    return std::get<T>(std::move(result));
}

void validate_key(patch_key_view key) {
    if (blank(key.surface_id))
        reject(refusal(reason::schema_value_required).patch(key).surface_id(key.surface_id).field_path("SurfaceId"));
}

void check_pages(std::int32_t before, std::int32_t after, std::int32_t delta) {
    if (delta < 0)
        reject(refusal(reason::value_outside_range).field_path("PagesRead").actual_integer(delta).minimum_integer(0));
    if (after < before)
        reject(refusal(reason::acquisition_contract_mismatch)
                   .field_path("PagesRead")
                   .actual_integer(after)
                   .previous_integer(before)
                   .minimum_integer(before));
    const auto expected = static_cast<std::int64_t>(after) - before;
    if (expected != delta)
        reject(refusal(reason::acquisition_contract_mismatch)
                   .field_path("PagesRead")
                   .actual_count(delta)
                   .expected_count(expected));
}

void write_key(form_writer& writer, patch_key_view key) {
    writer.array([&] {
        writer.text(key.surface_id);
        writer.integer(key.slot_x);
        writer.integer(key.slot_z);
    });
}

std::string scoped_digest(const map_effective_view& view, std::string_view root, const acquisition_request& request) {
    const fp::FpScope scope;
    std::string buffer;
    auto hash = digest_stream("");
    form_writer writer(scope, buffer, member_order::written, hash);
    writer.array([&] {
        writer.text("kemap/scoped/1");
        writer.text(root);
        writer.text(view.scope_digest);
        writer.integer(view.scope.frame.x);
        writer.integer(view.scope.frame.z);
        writer.array([&] {
            for (const auto& read : view.reads) {
                if (read.status != surface_patch_status::present)
                    continue;
                writer.array([&] {
                    write_key(writer, read.key);
                    writer.text(read.digest);
                });
            }
        });
        writer.array([&] {
            for (const auto& record : view.records) {
                writer.array([&] {
                    write_key(writer, record.reference.anchor);
                    writer.text(record.reference.id);
                });
            }
        });
        writer.array([&] {
            for (const auto& empty : view.known_empty) {
                writer.array([&] {
                    writer.text(empty.surface_id);
                    writer.integer(empty.slots.min_x);
                    writer.integer(empty.slots.min_z);
                    writer.integer(empty.slots.max_x);
                    writer.integer(empty.slots.max_z);
                });
            }
        });
        writer.array([&] {
            const std::set<std::string_view, ordinal_less> assets(request.asset_sha256.begin(),
                                                                  request.asset_sha256.end());
            for (const auto asset : assets)
                writer.text(asset);
        });
        writer.integer(request.query_policy_version);
        writer.integer(request.build_policy_version);
        writer.boolean(view.status == space_acquire_status::complete);
    });
    writer.flush();
    return hex_text(hash.digest());
}

class session_questions final : public acquisition_source {
  public:
    session_questions(surface_session& session, std::string_view request_digest) noexcept
        : session_(session), request_digest_(request_digest) {}

    std::string_view snapshot_id() const noexcept override { return session_.lease().picture().snapshot_id; }
    std::string_view root_sha256() const noexcept override {
        const auto* digest = std::get_if<std::string>(&session_.lease().picture().root->native_digest());
        return digest ? std::string_view(*digest) : std::string_view{};
    }
    acquisition_observation<acquisition_discovery> find() noexcept override;
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override;
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override;
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override {
        return session_.incidents(key);
    }
    lattice_result<bool> meets(const surface_patch& patch) noexcept override {
        return native_patch_meets(session_, patch);
    }
    const acquisition_reservations& reserved() const noexcept override { return session_.reserved(); }
    std::int32_t pages_read() const noexcept override { return session_.pages_read(); }
    bool vouches_for_patch_digests() const noexcept override { return true; }

  private:
    surface_session& session_;
    std::string_view request_digest_;
};

acquisition_observation<acquisition_discovery> session_questions::find() noexcept {
    const auto before = pages_read();
    auto found = session_.find();
    const auto delta = pages_read() - before;
    if (auto* patches = std::get_if<found_patches>(&found))
        return {acquisition_discovery{std::move(*patches), snapshot_id(), request_digest_}, delta};
    if (auto* error = std::get_if<refusal>(&found))
        return {std::move(*error), delta};
    if (const auto* exact = std::get_if<exact_status>(&found))
        return {*exact, delta};
    return {refusal(reason::out_of_memory), delta};
}

acquisition_observation<patch_answer> session_questions::read(patch_key_view key) noexcept {
    const auto before = pages_read();
    auto value = session_.read(key);
    return {std::move(value), pages_read() - before};
}

lattice_result<std::optional<effective_surface>> session_questions::surface(std::string_view id) noexcept {
    return native_acquisition_surface(session_, id);
}

} // namespace

lattice_result<std::optional<effective_surface>> native_acquisition_surface(surface_session& session,
                                                                            std::string_view id) noexcept {
    try {
        auto found = session.surface(id);
        if (auto* error = std::get_if<refusal>(&found))
            return std::move(*error);
        const auto* value = std::get<const map_surface*>(found);
        if (!value)
            return std::optional<effective_surface>{};
        const auto& row = *value->row;
        effective_surface result{value->ground, {}, {}, {}, {}};
        if (row.paint_target_surface_id)
            result.paint_target = *row.paint_target_surface_id;
        if (row.semantic_sha256)
            result.semantic_digest = *row.semantic_sha256;
        if (row.indoor_span) {
            const auto& span = *row.indoor_span;
            if (!span.parent_space || !span.parent_space->id || !span.parent_space->anchor)
                return refusal(reason::schema_value_required).surface_id(id).field_path("IndoorSpan.ParentSpace");
            result.indoor = space_indoor_span{span.id ? std::string_view(*span.id) : std::string_view{},
                                              {*span.parent_space->id, span.parent_space->anchor->view()},
                                              span.lower_offset_units,
                                              span.upper_offset_units,
                                              space_domain_tags(std::span(span.domain_tags))};
        }
        return std::optional(result);
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

lattice_result<bool> native_patch_meets(surface_session& session, const surface_patch& patch) noexcept {
    try {
        const auto id = patch.data().key.surface_id;
        // The window has captured this surface, so nobody pays for it again.
        const auto* surface = session.lease().surface(id);
        if (!surface)
            return refusal(reason::reference_missing).surface_id(id).field_path("Surface");
        membership_rect window{};
        surface_slot_rect near{}, own{};
        require(scope_rectangle(session.scope(), window));
        require(window_cells(window, surface->ground.frame, near));
        require(patch_cells(patch.data(), own));
        return own.overlaps(near);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const not_exact& error) {
        return error.status;
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

namespace {

class native_window final : public acquisition_window {
  public:
    std::vector<patch_key_view> bounds(const space_scope& scope, const acquisition_facts& facts,
                                       const acquisition_keys& reserved,
                                       const bound_surface_lookup& surface) const override {
        return collect_native_bound_slots(scope, facts, reserved, surface);
    }
};

} // namespace

struct scoped_acquisition::storage {
    std::vector<surface_role> roles;
    std::vector<std::string> space_names;
    std::vector<std::string_view> space_views;
    std::vector<std::string> storey_text;
    std::vector<space_storey> storeys;
    std::string snapshot;
    std::string scope_digest;
    std::string identity;
    std::unique_ptr<acquisition_facts> facts;
    std::shared_ptr<const void> pinned_text;
};

scoped_acquisition::scoped_acquisition(const acquisition_request& request) : data_(std::make_unique<storage>()) {
    view_.scope = request.scope;
    data_->pinned_text = request.pinned_text;
    data_->roles.assign(request.scope.roles.begin(), request.scope.roles.end());
    view_.scope.roles = data_->roles;
    if (request.scope.space_ids) {
        data_->space_names.assign(request.scope.space_ids->begin(), request.scope.space_ids->end());
        data_->space_views.assign(data_->space_names.begin(), data_->space_names.end());
        view_.scope.space_ids = std::span<const std::string_view>(data_->space_views);
    }
}

scoped_acquisition::~scoped_acquisition() = default;

std::uint64_t scoped_acquisition::retained_bytes() const noexcept {
    namespace charge = membership_byte_sizes;
    constexpr std::uint64_t storey_row = 48;
    static_assert(sizeof(space_storey) <= storey_row);
    const auto& data = *data_;
    return data.roles.size() * sizeof(surface_role) + charge::id * data.space_views.size() +
           storey_row * data.storeys.size() + charge::rank * (data.space_names.size() + data.storey_text.size()) +
           (data.facts ? data.facts->retained_bytes() : 0);
}

std::uint64_t scoped_acquisition::excluded_bytes() const noexcept {
    namespace charge = membership_byte_sizes;
    constexpr std::uint64_t base = 800, text_row = 32;
    static_assert(!charge::release_container_layout ||
                  sizeof(scoped_acquisition) + sizeof(storage) + charge::shared_control <= base);
    static_assert(!charge::release_container_layout || sizeof(std::string) <= text_row);
    const auto& data = *data_;
    auto bytes = base + data.snapshot.size() + data.scope_digest.size() + data.identity.size() + 48;
    for (const auto& text : data.space_names)
        bytes += text_row - charge::rank + text.size() + 16;
    for (const auto& text : data.storey_text)
        bytes += text_row - charge::rank + text.size() + 16;
    return bytes + (data.facts ? data.facts->excluded_bytes() : 0);
}

class acquisition_run final : private window_reader {
  public:
    acquisition_run(scoped_acquisition& result, acquisition_source& source,
                    scene_acquisition_admission::workspace* workspace)
        : result_(result), source_(source), facts_(std::make_unique<acquisition_facts>()), root_(source.root_sha256()),
          limits_(result.view_.scope.limits), workspace_(workspace) {
        result_.data_->snapshot = source_.snapshot_id();
    }

    void run(const acquisition_request& request, const acquisition_window& window);

  private:
    void discover();
    void read(patch_key_view key, bool record_anchor) override;
    std::span<const surface_incident_record> incidents(patch_key_view key) override;
    std::span<const surface_incident_record> over(const membership_rect& window) override {
        return answer_of(source_.over(window));
    }
    std::span<const record_ref> stored_over(const membership_rect& window) override {
        return answer_of(source_.stored_over(window));
    }
    bool meets(const surface_patch& patch) override { return answer_of(source_.meets(patch)); }
    std::vector<patch_key_view> bounds(const acquisition_keys& for_lines) override;
    void check_depth(std::int64_t depth) override { check_count(depth, limits_.record_depth, "MaxRecordDepth"); }
    void reconcile(std::optional<patch_key_view> added = {});
    void reserve(std::uint64_t bytes) override {
        if (workspace_)
            workspace_->reserve(bytes);
    }
    void capture_read(patch_answer row, bool vouches);
    const effective_surface& surface(std::string_view id) override;
    effective_surface look(std::string_view id) override;

    scoped_acquisition& result_;
    acquisition_source& source_;
    std::unique_ptr<acquisition_facts> facts_;
    std::string root_;
    const space_query_limits& limits_;
    scene_acquisition_admission::workspace* workspace_;
    acquisition_keys reserved_;
    const acquisition_window* window_ = nullptr;
};

void acquisition_run::run(const acquisition_request& request, const acquisition_window& window) {
    auto& view = result_.view_;
    const auto& snapshot = result_.data_->snapshot;
    if (blank(snapshot))
        reject(refusal(reason::schema_value_required)
                   .field_path("SnapshotId")
                   .actual_snapshot(std::string_view(snapshot)));
    if (auto error = validate_surface_digest(root_))
        reject(*error);
    window.validate_identity({snapshot, root_});
    window_ = &window;
    try {
        discover();
        window_expansion expansion(*facts_, request, window, *this);
        for (const auto key : reserved_)
            expansion.found(key);
        expansion.run();
        view.status = facts_->complete() ? space_acquire_status::complete : space_acquire_status::incomplete;
        facts_->publish(view, window);
        result_.data_->facts = std::move(facts_);
    } catch (limit_reached& error) {
        view.status = space_acquire_status::capacity_exceeded;
        if (error.detail.has(refusal_field::budget))
            result_.capacity_ = std::move(error.detail);
    } catch (const not_exact&) {
        view.status = space_acquire_status::not_representable;
    }
    auto& data = *result_.data_;
    const auto storeys = window.storeys();
    if (data.pinned_text)
        view.building.storeys = storeys;
    else {
        const auto instances = static_cast<std::size_t>(
            std::ranges::count_if(storeys, [](const auto& storey) { return storey.instance.has_value(); }));
        data.storey_text.reserve(storeys.size() + instances);
        data.storeys.reserve(storeys.size());
        for (const auto& storey : storeys) {
            const auto id = std::string_view(data.storey_text.emplace_back(storey.id));
            auto instance = storey.instance;
            if (instance)
                instance = data.storey_text.emplace_back(*instance);
            data.storeys.push_back({id, instance, storey.version});
        }
        view.building.storeys = data.storeys;
    }
    window.publish(view);
    result_.pages_read_ = source_.pages_read();
    result_.data_->identity = scoped_digest(view, root_, request);
    view.witness = {snapshot, result_.data_->identity, view.scope.frame, request.query_policy_version,
                    view.status == space_acquire_status::complete};
}

void acquisition_run::capture_read(patch_answer row, bool vouches) {
    reserve(64);
    facts_->read(std::move(row), vouches);
}

void acquisition_run::discover() {
    const auto before = source_.pages_read();
    auto observation = source_.find();
    auto answer = answer_of(std::move(observation.value));
    check_pages(before, source_.pages_read(), observation.pages_read);
    if (answer.snapshot != result_.data_->snapshot)
        reject(refusal(reason::acquisition_snapshot_changed)
                   .field_path("SnapshotId")
                   .expected_snapshot(std::string_view(result_.data_->snapshot))
                   .actual_snapshot(answer.snapshot));
    if (answer.scope_digest != result_.view_.scope_digest)
        reject(refusal(reason::acquisition_contract_mismatch)
                   .field_path("Scope.Digest")
                   .expected_hash(result_.view_.scope_digest)
                   .actual_hash(answer.scope_digest));
    auto& found = answer.found;
    if (found.status > find_status::capacity_exceeded)
        reject(refusal(reason::schema_enum_unsupported)
                   .field_path("Status")
                   .enum_type("MapFindStatus")
                   .actual_integer(static_cast<std::int64_t>(found.status)));
    for (const auto& key : source_.reserved())
        validate_key(key.view());
    if (source_.reserved().size() > static_cast<std::size_t>(limits_.candidate_patches))
        reject(refusal(reason::work_capacity_exceeded)
                   .field_path("ReservedPatchKeys")
                   .budget("MaxCandidatePatches")
                   .limit(limits_.candidate_patches)
                   .actual_count(static_cast<std::int64_t>(source_.reserved().size())));
    if (found.status == find_status::capacity_exceeded)
        stop_at_capacity(found.capacity ? std::move(*found.capacity) : refusal(reason::work_capacity_exceeded));
    if (found.status == find_status::incomplete)
        facts_->end_search_early();
    reserve(64U * source_.reserved().size());
    for (const auto& key : source_.reserved())
        reserved_.insert(facts_->key(key.view()));
    for (const auto& range : found.known_empty) {
        surface(range.surface_id);
        reserve(64);
        facts_->empty(range.surface_id, range.slots);
    }
    for (auto& row : found.patches) {
        if (row.status != surface_patch_status::present || !reserved_.contains(row.key.view()))
            reject(refusal(reason::acquisition_contract_mismatch)
                       .patch(row.key.view())
                       .patch_status(static_cast<std::uint8_t>(row.status))
                       .field_path(row.status != surface_patch_status::present ? "Patches.Status" : "Patches.Key"));
        surface(row.key.surface_id);
        capture_read(std::move(row), source_.vouches_for_patch_digests());
    }
    for (auto& row : found.unavailable) {
        const auto key = row.key.view();
        validate_key(key);
        const auto status = row.status;
        if (status < surface_patch_status::unloaded || status > surface_patch_status::corrupt)
            reject(refusal(reason::schema_enum_unsupported)
                       .patch(key)
                       .patch_status(static_cast<std::uint8_t>(status))
                       .field_path("Unavailable.Status")
                       .enum_type("MapPatchStatus")
                       .actual_integer(static_cast<std::int64_t>(status)));
        if (row.patch)
            reject(refusal(reason::acquisition_contract_mismatch)
                       .patch(key)
                       .patch_status(static_cast<std::uint8_t>(status))
                       .field_path("Unavailable.Patch"));
        surface(row.key.surface_id);
        if (reserved_.contains(key))
            capture_read(std::move(row), false);
        else
            facts_->unavailable("patch", key, status);
    }
    const auto covered = facts_->empty_reservations(reserved_);
    for (const auto key : reserved_) {
        if (facts_->read_at(key))
            continue;
        if (!covered.contains(key))
            reject(refusal(reason::acquisition_contract_mismatch).patch(key).field_path("ReservedPatchKeys"));
        capture_read(
            {{std::string(key.surface_id), key.slot_x, key.slot_z}, surface_patch_status::known_empty, {}, {}, {}},
            false);
    }
    reconcile();
}

std::vector<patch_key_view> acquisition_run::bounds(const acquisition_keys& for_lines) {
    try {
        // What was read for a line alone counts as not asked for.
        acquisition_keys asked;
        if (!for_lines.empty())
            std::ranges::set_difference(reserved_, for_lines, std::inserter(asked, asked.end()),
                                        surface_detail::key_less{});
        return window_->bounds(result_.view_.scope, *facts_, for_lines.empty() ? reserved_ : asked,
                               [&](auto id) -> const effective_surface& { return surface(id); });
    } catch (refusal_error& error) {
        if (error.detail.reason == reason::work_capacity_exceeded)
            stop_at_capacity(std::move(error.detail));
        throw;
    }
}

std::span<const surface_incident_record> acquisition_run::incidents(patch_key_view key) {
    const auto records = answer_of(source_.incidents(key));
    if (!records)
        facts_->unavailable("patch", key, surface_patch_status::unloaded);
    reconcile();
    return records.value_or(std::span<const surface_incident_record>{});
}

void acquisition_run::read(patch_key_view key, bool record_anchor) {
    const bool fresh = !reserved_.contains(key);
    if (fresh)
        check_count(static_cast<std::int64_t>(reserved_.size()) + 1, limits_.candidate_patches, "MaxCandidatePatches");
    if (record_anchor)
        check_count(static_cast<std::int64_t>(result_.record_reads_) + 1, limits_.record_reads, "MaxRecordReads");
    surface(key.surface_id);
    if (fresh) {
        reserve(64);
        reserved_.insert(facts_->key(key));
    }
    const auto before = source_.pages_read();
    if (record_anchor)
        ++result_.record_reads_;
    auto observation = source_.read(key);
    auto row = answer_of(std::move(observation.value));
    check_pages(before, source_.pages_read(), observation.pages_read);
    reconcile(fresh ? std::optional(key) : std::nullopt);
    if (row.key.view() != key)
        reject(refusal(reason::acquisition_contract_mismatch)
                   .patch(row.key.view())
                   .expected_patch(key)
                   .field_path("ReadPatch.Key"));
    capture_read(std::move(row), source_.vouches_for_patch_digests());
}

void acquisition_run::reconcile(std::optional<patch_key_view> added) {
    const auto actual = source_.snapshot_id();
    const auto& expected = result_.data_->snapshot;
    if (actual != expected)
        reject(refusal(reason::acquisition_snapshot_changed)
                   .field_path("SnapshotId")
                   .expected_snapshot(std::string_view(expected))
                   .actual_snapshot(actual));
    const auto root = source_.root_sha256();
    if (root != root_)
        reject(refusal(reason::acquisition_snapshot_changed)
                   .field_path("RootSha256")
                   .expected_hash(std::string_view(root_))
                   .actual_hash(root));
    const auto& keys = source_.reserved();
    if (keys.size() != reserved_.size() || (added && !keys.contains(*added)))
        reject(refusal(reason::acquisition_snapshot_changed).field_path("ReservedPatchKeys"));
}

effective_surface acquisition_run::look(std::string_view id) {
    const auto found = answer_of(source_.surface(id));
    if (!found)
        reject(refusal(reason::reference_missing).surface_id(id).field_path("Surface"));
    const auto& ground = found->ground;
    if (ground.id != id)
        reject(refusal(reason::authored_value_mismatch).surface_id(id).field_path("Surface.Id").actual_text(ground.id));
    if (ground.role > 2 || ground.policy > 1) {
        const bool role = ground.role > 2;
        reject(refusal(reason::schema_enum_unsupported)
                   .surface_id(id)
                   .field_path(role ? "Role" : "PresencePolicy")
                   .enum_type(role ? "MapSurfaceRole" : "MapPresencePolicy")
                   .actual_integer(role ? ground.role : ground.policy));
    }
    if (auto error = check_frame(ground.frame))
        reject(*error);
    return *found;
}

const effective_surface& acquisition_run::surface(std::string_view id) {
    for (auto next = id; !facts_->surface(next);) {
        const auto captured = look(next);
        const auto pinned = static_cast<bool>(result_.data_->pinned_text);
        reserve(192U + (!pinned && captured.indoor ? 16U * captured.indoor->domain_tags.size() : 0U));
        facts_->add_surface(captured, pinned);
        const auto* owned = facts_->surface(next);
        reconcile();
        if (!owned->paint_target)
            break;
        next = *owned->paint_target;
    }
    return *facts_->surface(id);
}

std::shared_ptr<const surface_patch> scoped_acquisition::patch_owner(patch_key_view key) const noexcept {
    return data_->facts ? data_->facts->patch_owner(key) : nullptr;
}

scoped_acquisition_result scoped_acquisition::acquire(acquisition_source& source,
                                                      const acquisition_request& request) noexcept {
    return acquire_window(source, request, native_window{});
}

scoped_acquisition_result scoped_acquisition::acquire_window(acquisition_source& source,
                                                             const acquisition_request& request,
                                                             const acquisition_window& window) noexcept {
    try {
        if (auto error = check_scope(request.scope))
            return std::move(*error);
        for (const auto asset : request.asset_sha256)
            if (auto error = validate_surface_digest(asset))
                return std::move(*error);
        if (request.query_policy_version < 1 || request.build_policy_version < 1)
            return refusal(reason::value_outside_range).field_path("QueryPolicyVersion").minimum_integer(1);
        auto digest = scope_digest(request.scope);
        if (auto* error = std::get_if<refusal>(&digest))
            return std::move(*error);
        if (request.scene_workspace)
            request.scene_workspace->reserve(
                384U + 8U * request.asset_sha256.size() + 4U * request.scope.roles.size() +
                8U * request.scope.space_ids.value_or(std::span<const std::string_view>{}).size());
        auto result = std::shared_ptr<scoped_acquisition>(new scoped_acquisition(request));
        result->data_->scope_digest = std::get<std::string>(std::move(digest));
        result->view_.scope_digest = result->data_->scope_digest;
        acquisition_run(*result, source, request.scene_workspace).run(request, window);
        return result;
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

scoped_acquisition_result scoped_acquisition::acquire(surface_session& source,
                                                      const acquisition_request& request) noexcept {
    auto digest = scope_digest(source.scope());
    if (const auto* text = std::get_if<std::string>(&digest)) {
        session_questions questions(source, *text);
        return acquire(questions, request);
    }
    auto* error = std::get_if<refusal>(&digest);
    return error ? std::move(*error) : refusal(reason::out_of_memory);
}

} // namespace khaoz::worlddata::map
