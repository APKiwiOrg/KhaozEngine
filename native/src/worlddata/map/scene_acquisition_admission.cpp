#include "scene_acquisition_admission.hpp"

#include "int128.hpp"
#include "map_text.hpp"
#include "paint_work.hpp"
#include "refusal_error.hpp"
#include "scene_generation.hpp"
#include "scene_metadata_bytes.hpp"
#include "scoped_scene.hpp"

#include <algorithm>
#include <array>
#include <cassert>
#include <cstddef>
#include <limits>
#include <map>
#include <mutex>
#include <optional>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct resource_less {
    using is_transparent = void;

    template <typename First, typename Second> bool operator()(const First& a, const Second& b) const noexcept {
        const auto kinds = ordinal_compare(a.first, b.first);
        return kinds == 0 ? ordinal_compare(a.second, b.second) < 0 : kinds < 0;
    }
};

struct resource_ceiling {
    std::string_view kind;
    std::string_view budget;
    std::uint64_t scene_foliage_discovery_work::* count;
    std::int32_t scene_foliage_limits::* maximum;
};

constexpr std::array resource_ceilings{
    resource_ceiling{"Foliage", "MaxChunkDescriptors", &scene_foliage_discovery_work::chunks,
                     &scene_foliage_limits::chunks},
    resource_ceiling{"Placement", "MaxPlacements", &scene_foliage_discovery_work::placements,
                     &scene_foliage_limits::placements},
    resource_ceiling{"Patch", "MaxSurfacePatches", &scene_foliage_discovery_work::patches,
                     &scene_foliage_limits::patches}};

refusal exceeded(std::string_view budget, uint128 amount, std::int64_t allowance) noexcept {
    auto error = refusal(refusal_reason::work_capacity_exceeded).budget(budget).limit(allowance);
    constexpr auto max_count = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    if (amount <= uint128::from(max_count))
        error.actual_count(static_cast<std::int64_t>(amount.low));
    return error;
}

[[noreturn]] void exhausted(std::string_view budget, uint128 amount, std::int64_t allowance) {
    reject(exceeded(budget, amount, allowance));
}

} // namespace

struct scene_acquisition_admission::state {
    explicit state(const scene_acquisition_limits& requested) : limits(requested) {}

    scene_acquisition_limits limits;
    // Revoking the optional cache can release payload owners settled by this ledger.
    mutable std::recursive_mutex mutex;
    std::set<std::pair<std::string, std::string>, resource_less> resources;
    std::map<const surface_patch*, std::weak_ptr<const retention>> patches;
    /// Every water query keeps this state, and the library of Microsoft takes memory for an empty set.
    std::optional<std::set<std::string, ordinal_less>> painted;
    std::size_t forgotten_resources = 0;
    scene_foliage_discovery_work foliage;
    std::int32_t scopes = 0;
    std::uint64_t faces = 0;
    std::uint64_t transient = 0;
    std::uint64_t retained = 0;
    std::uint64_t peak = 0;
    std::uint64_t peak_transient = 0;
    std::uint64_t optional_bytes = 0;
    optional_workspace* optional = nullptr;

    /// The managed ledger looks at the bytes of a compilation before its faces.
    [[nodiscard]] std::optional<refusal> face_refusal(std::uint64_t more) const noexcept {
        const auto demand = uint128::from(faces) + uint128::from(more);
        if (demand <= uint128::from(static_cast<std::uint64_t>(limits.prepared_faces)))
            return std::nullopt;
        constexpr std::uint64_t reference_bytes_per_face = 1280;
        const auto reference_demand = uint128::from(retained + transient) + product(more, reference_bytes_per_face);
        const auto byte_limit = limits.demand.prepared_bytes;
        return reference_demand > uint128::from(static_cast<std::uint64_t>(byte_limit))
                   ? exceeded("MaxPreparedBytes", reference_demand, byte_limit)
                   : exceeded("MaxPreparedFaces", demand, limits.prepared_faces);
    }
};

scene_acquisition_admission::scene_acquisition_admission(const scene_acquisition_limits& limits)
    : control_(std::make_shared<state>(limits)) {
    if (limits.patch_scopes < 0 || limits.prepared_faces < 0 || limits.demand.selected_resources < 0 ||
        limits.demand.prepared_bytes < 0)
        throw std::invalid_argument("negative scene allowance");
}

void scene_acquisition_admission::before_scope() {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    if (ledger.scopes >= ledger.limits.patch_scopes)
        exhausted("MaxPatchScopes", uint128::from(static_cast<std::uint64_t>(ledger.scopes) + 1),
                  ledger.limits.patch_scopes);
    ++ledger.scopes;
}

std::optional<refusal> scene_acquisition_admission::count_work(plant_chunk_work done) noexcept {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    ledger.scopes += done.scopes;
    if (auto refused = ledger.face_refusal(done.faces))
        return refused;
    ledger.faces += done.faces;
    return std::nullopt;
}

void scene_acquisition_admission::before_resource(std::string_view kind, std::string_view id) {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    if (ledger.resources.contains(std::pair(kind, id)))
        return;
    const auto limit = ledger.limits.demand.selected_resources;
    if (ledger.resources.size() >= static_cast<std::size_t>(limit))
        exhausted("MaxSelectedResources", uint128::from(ledger.resources.size() + 1), limit);
    const std::span ceilings(resource_ceilings);
    const auto row = std::ranges::find(ceilings, kind, &resource_ceiling::kind);
    const auto counted = row != ceilings.end();
    if (counted && ledger.limits.demand.foliage) {
        const auto maximum = (*ledger.limits.demand.foliage).*(row->maximum);
        const auto used = ledger.foliage.*(row->count);
        if (maximum < 0 || used >= static_cast<std::uint64_t>(maximum))
            exhausted(row->budget, uint128::from(used + 1), maximum);
    }
    ledger.resources.emplace(kind, id);
    if (counted)
        ++(ledger.foliage.*(row->count));
}

void scene_acquisition_admission::forget_names() noexcept {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    ledger.forgotten_resources += ledger.resources.size();
    ledger.resources.clear();
    ledger.painted.reset();
}

void scene_acquisition_admission::before_patch(patch_key_view key) { before_resource("Patch", scene_patch_id(key)); }

void scene_acquisition_admission::before_paint_target(std::string_view id) {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    if (ledger.painted && ledger.painted->contains(id))
        return;
    auto& used = ledger.foliage.paint_targets;
    if (const auto maximum = ledger.limits.paint_targets; maximum && std::cmp_greater_equal(used, *maximum))
        exhausted("MaxPaintTargets", uint128::from(used + 1), *maximum);
    if (!ledger.painted)
        ledger.painted.emplace();
    ledger.painted->emplace(id);
    ++used;
}

void scene_acquisition_admission::require_source(std::uint64_t bytes) const {
    const auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    if (!ledger.limits.demand.foliage)
        return;
    const auto maximum = ledger.limits.demand.foliage->source_bytes;
    const auto total = uint128::from(ledger.foliage.source_bytes) + uint128::from(bytes);
    if (maximum < 0 || total > uint128::from(static_cast<std::uint64_t>(maximum)))
        exhausted("MaxSourceUtf8Bytes", total, maximum);
}

void scene_acquisition_admission::record_source(std::uint64_t bytes) {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    ledger.foliage.source_bytes += bytes;
}

scene_acquisition_admission::patch_hold scene_acquisition_admission::retain_patch(const map_root& root,
                                                                                  const surface_patch& patch) {
    if (scene_patch_is_embedded(root, patch))
        return {};

    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    const auto previous = ledger.patches.find(&patch);
    if (previous != ledger.patches.end())
        if (auto ownership = previous->second.lock())
            return {std::move(ownership), 0};

    const auto bytes = static_cast<std::uint64_t>(paint::take(scene_patch_clone_bytes(patch.data())));
    if (bytes == 0)
        return {};
    const auto limit = ledger.limits.demand.prepared_bytes;
    const auto demand = [&] { return uint128::from(ledger.retained + ledger.transient) + uint128::from(bytes); };
    if (ledger.optional &&
        demand() + uint128::from(ledger.optional_bytes) > uint128::from(static_cast<std::uint64_t>(limit)))
        ledger.optional->revoke();
    const auto requested = demand();
    if (requested > uint128::from(static_cast<std::uint64_t>(limit)))
        exhausted("MaxPreparedBytes", requested, limit);

    auto ownership = std::shared_ptr<retention>(new retention(control_));
    ledger.patches.insert_or_assign(&patch, ownership);
    ledger.retained += bytes;
    ledger.peak = std::max(ledger.peak, requested.low + ledger.optional_bytes);
    ownership->bytes_ = bytes;
    ownership->patch_ = &patch;
    return {std::move(ownership), bytes};
}

scene_acquisition_admission::workspace scene_acquisition_admission::begin() const { return workspace(control_); }

const scene_acquisition_limits& scene_acquisition_admission::limits() const noexcept { return control_->limits; }

scene_admission_counts scene_acquisition_admission::counts() const {
    const auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    return {ledger.scopes,    ledger.faces,    ledger.forgotten_resources + ledger.resources.size(),
            ledger.transient, ledger.retained, ledger.peak,
            ledger.foliage};
}

std::uint64_t scene_acquisition_admission::peak_transient_bytes() const {
    const auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    return ledger.peak_transient;
}

bool scene_acquisition_admission::can_reserve(std::uint64_t bytes) const {
    const auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    const auto limit = static_cast<std::uint64_t>(ledger.limits.demand.prepared_bytes);
    return bytes <= limit - ledger.retained - ledger.transient;
}

scene_acquisition_admission::optional_workspace::optional_workspace(scene_acquisition_admission& admission, void* owner,
                                                                    void (*discard)(void*) noexcept)
    : control_(admission.control_), owner_(owner), discard_(discard) {
    std::scoped_lock lock(control_->mutex);
    if (!control_->optional)
        control_->optional = this;
}

scene_acquisition_admission::optional_workspace::~optional_workspace() {
    std::scoped_lock lock(control_->mutex);
    if (control_->optional == this) {
        control_->optional = nullptr;
        control_->optional_bytes = 0;
    }
}

bool scene_acquisition_admission::optional_workspace::try_reserve(std::uint64_t bytes) {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    const auto live = ledger.retained + ledger.transient + ledger.optional_bytes;
    if (ledger.optional != this || bytes > static_cast<std::uint64_t>(ledger.limits.demand.prepared_bytes) - live)
        return false;
    ledger.optional_bytes += bytes;
    ledger.peak = std::max(ledger.peak, live + bytes);
    ledger.peak_transient = std::max(ledger.peak_transient, ledger.transient + ledger.optional_bytes);
    return true;
}

std::uint64_t scene_acquisition_admission::optional_workspace::bytes() const {
    const auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    return ledger.optional == this ? ledger.optional_bytes : 0;
}

void scene_acquisition_admission::optional_workspace::release(std::uint64_t bytes) noexcept {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    if (ledger.optional == this) {
        assert(bytes <= ledger.optional_bytes);
        ledger.optional_bytes -= bytes;
    }
}

void scene_acquisition_admission::optional_workspace::revoke() noexcept {
    assert(control_->optional == this);
    control_->optional = nullptr;
    control_->optional_bytes = 0;
    discard_(owner_);
}

scene_acquisition_admission::workspace::workspace(workspace&& other) noexcept
    : control_(std::move(other.control_)), held_(std::exchange(other.held_, 0)) {}

scene_acquisition_admission::workspace::~workspace() {
    if (held_ != 0)
        release(held_);
}

void scene_acquisition_admission::workspace::charge(demand more) {
    const auto [bytes, faces] = more;
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    const auto byte_limit = ledger.limits.demand.prepared_bytes;
    const auto total = [&] { return uint128::from(ledger.retained + ledger.transient) + uint128::from(more.bytes); };
    if (ledger.optional &&
        total() + uint128::from(ledger.optional_bytes) > uint128::from(static_cast<std::uint64_t>(byte_limit)))
        ledger.optional->revoke();
    const auto requested = total();
    if (requested > uint128::from(static_cast<std::uint64_t>(byte_limit)))
        exhausted("MaxPreparedBytes", requested, byte_limit);
    if (const auto refused = ledger.face_refusal(faces))
        reject(*refused);
    ledger.transient += bytes;
    ledger.faces += faces;
    held_ += bytes;
    ledger.peak = std::max(ledger.peak, requested.low + ledger.optional_bytes);
    ledger.peak_transient = std::max(ledger.peak_transient, ledger.transient + ledger.optional_bytes);
}

void scene_acquisition_admission::workspace::reserve(std::uint64_t bytes) { charge({bytes, 0}); }

void scene_acquisition_admission::workspace::reserve_compilation(std::uint64_t faces, std::uint64_t bytes) {
    charge({bytes, faces});
}

void scene_acquisition_admission::workspace::release(std::uint64_t bytes) noexcept {
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    ledger.transient -= bytes;
    held_ -= bytes;
}

void scene_acquisition_admission::workspace::keep(std::uint64_t bytes) {
    if (bytes > held_)
        reserve(bytes - held_);
    else
        release(held_ - bytes);
}

void scene_acquisition_admission::workspace::transfer_to(workspace& destination, std::uint64_t bytes) noexcept {
    assert(control_ == destination.control_ && bytes <= held_);
    held_ -= bytes;
    destination.held_ += bytes;
}

std::shared_ptr<const scene_acquisition_admission::retention>
scene_acquisition_admission::workspace::publish(std::uint64_t bytes) {
    keep(bytes);
    auto lease = std::shared_ptr<retention>(new retention(control_));
    auto& ledger = *control_;
    std::scoped_lock lock(ledger.mutex);
    ledger.transient -= held_;
    ledger.retained += bytes;
    held_ = 0;
    lease->bytes_ = bytes;
    return lease;
}

scene_acquisition_admission::retention::~retention() {
    if (bytes_ != 0) {
        auto& ledger = *control_;
        std::scoped_lock lock(ledger.mutex);
        ledger.retained -= bytes_;
        if (patch_ != nullptr) {
            const auto at = ledger.patches.find(patch_);
            if (at != ledger.patches.end() && at->second.expired())
                ledger.patches.erase(at);
        }
    }
}

} // namespace khaoz::worlddata::map
