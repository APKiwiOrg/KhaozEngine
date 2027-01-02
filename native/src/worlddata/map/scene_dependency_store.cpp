#include "scene_dependency_store.hpp"

#include "effective_product.hpp"
#include "scene_generation.hpp"
#include "scene_preparation_inventory.hpp"
#include "scoped_acquisition.hpp"

#include <algorithm>
#include <new>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map {

namespace {

constexpr std::uint64_t stamp_row_bytes = 160;
constexpr std::uint64_t query_cache_row_bytes = 128;

static_assert(!std::is_nothrow_constructible_v<scene_dependency_store::payload_capture, scene_dependency_store&>);

} // namespace

scene_query_profile scene_query_key(const space_query_limits& limits) noexcept {
    const auto refine = limits.refinement.value_or(space_refinement_limits{});
    return {limits.candidate_patches,
            limits.inspected_faces,
            limits.support_intersections,
            limits.page_reads,
            limits.record_reads,
            limits.record_depth,
            limits.refinement.has_value() ? 1 : 0,
            refine.source_faces_per_bound,
            refine.pair_checks,
            refine.faces,
            refine.vertices,
            refine.context_patches,
            refine.context_faces};
}

scene_dependency_store::scene_dependency_store(const scene_source& generation, scene_acquisition_admission& admission)
    : generation_(generation), admission_(admission),
      cache_(admission, this, [](void* context) noexcept { static_cast<scene_dependency_store*>(context)->discard(); }),
      stored_(!generation.ground()->folder().empty()) {
    const auto folder = generation.ground()->folder();
    const auto bytes = 128U + 4U * folder.size();
    if (stored_ && cache_.try_reserve(bytes))
        try {
            file_source_.emplace(std::u8string(folder.begin(), folder.end()));
        } catch (const std::bad_alloc&) {
            cache_.release(bytes);
        } catch (...) {
            cache_.release(bytes);
        }
}

scene_dependency_store::payload_capture::payload_capture(scene_dependency_store& store)
    : store_(store), valid_(!store.stored_ || store.file_source_.has_value()) {
    store_.active_capture_ = this;
}

scene_dependency_store::payload_capture::~payload_capture() {
    store_.active_capture_ = nullptr;
    store_.cache_.release(stamp_row_bytes * files_.size());
}

surface_payload_observer scene_dependency_store::payload_capture::observer() noexcept {
    if (!store_.stored_ || !valid_)
        return {};
    return {this, [](void* context, surface_file_kind kind, std::string_view digest) noexcept {
                static_cast<payload_capture*>(context)->read(kind, digest);
            }};
}

void scene_dependency_store::payload_capture::discard() noexcept {
    files_.clear();
    valid_ = false;
}

void scene_dependency_store::payload_capture::read(surface_file_kind kind, std::string_view digest) noexcept {
    if (!valid_ || !store_.file_source_)
        return;
    const auto invalidate = [&] {
        store_.cache_.release(stamp_row_bytes * files_.size());
        discard();
    };
    if (digest.size() != 64) {
        invalidate();
        return;
    }
    const auto stamp = stamp_surface_file(*store_.file_source_, kind, digest);
    if (!stamp) {
        invalidate();
        return;
    }
    file_key key{kind, {}};
    std::ranges::copy(digest, key.digest.begin());
    if (const auto found = files_.find(key); found != files_.end()) {
        if (found->second != *stamp)
            invalidate();
        return;
    }
    if (!store_.cache_.try_reserve(stamp_row_bytes)) {
        invalidate();
        return;
    }
    try {
        files_.emplace(key, *stamp);
    } catch (const std::bad_alloc&) {
        store_.cache_.release(stamp_row_bytes);
        invalidate();
    }
}

bool scene_dependency_store::matches(const stamps& files) const noexcept {
    if (files.empty())
        return true;
    if (!file_source_)
        return false;
    for (const auto& [key, stamp] : files)
        if (stamp_surface_file(*file_source_, key.kind, std::string_view(key.digest.data(), key.digest.size())) !=
            stamp)
            return false;
    return true;
}

bool scene_dependency_store::query_order::operator()(const query_key& left, const query_key& right) const noexcept {
    if (const auto compare = key_compare(left.patch, right.patch); compare != 0)
        return compare < 0;
    return left.limits < right.limits;
}

patch_key_view scene_dependency_store::pinned(patch_key_view key) const noexcept {
    if (const auto* surface = generation_.surface(key.surface_id))
        return {surface->ground.id, key.slot_x, key.slot_z};
    return key;
}

void scene_dependency_store::discard() noexcept {
    native_.clear();
    product_.reset();
    file_source_.reset();
    if (active_capture_)
        active_capture_->discard();
}

void scene_dependency_store::forget_cached_resolution() noexcept {
    if (product_) {
        cache_.release(product_->metadata + stamp_row_bytes * product_->files.size());
        product_.reset();
    }
}

void scene_dependency_store::begin_native_pass() {
    queries_.clear();
    lone_.clear();
}

std::shared_ptr<const scoped_acquisition>
scene_dependency_store::borrow_query(patch_key_view key, const scene_query_profile& limits,
                                     scene_acquisition_admission::workspace& workspace) {
    const auto found = native_.find({key, limits});
    if (found == native_.end())
        return {};
    auto& held = found->second;
    if (!matches(held.files)) {
        cache_.release(query_cache_row_bytes + held.bytes + stamp_row_bytes * held.files.size());
        native_.erase(found);
        return {};
    }
    if (!admission_.can_reserve(held.bytes))
        return {};
    const auto kept = held.view;
    workspace.reserve(held.bytes);
    return kept;
}

void scene_dependency_store::remember_query(
    patch_key_view key, const scene_query_profile& limits, std::shared_ptr<const scoped_acquisition> view,
    std::uint64_t bytes, payload_capture& capture,
    std::optional<std::vector<std::shared_ptr<const scene_acquisition_admission::retention>>> patches) {
    ++work_.native_queries;
    if (!patches)
        return;
    bytes += 16 * patches->size();
    const auto reservation = query_cache_row_bytes + bytes;
    if (!capture.valid_ || !cache_.try_reserve(reservation))
        return;
    try {
        const auto [at, inserted] = native_.try_emplace(query_key{pinned(key), limits});
        auto& held = at->second;
        if (!inserted)
            cache_.release(query_cache_row_bytes + held.bytes + stamp_row_bytes * held.files.size());
        held.view = std::move(view);
        held.patches = std::move(*patches);
        held.bytes = bytes;
        held.files.clear();
        held.files.swap(capture.files_);
    } catch (...) {
        cache_.release(reservation);
        throw;
    }
}

void scene_dependency_store::record_query(patch_key_view key) { queries_.push_back(pinned(key)); }

void scene_dependency_store::record_lone(std::span<const record_ref> records) {
    lone_.insert(lone_.end(), records.begin(), records.end());
}

bool scene_dependency_store::same_resolution(std::span<const std::string_view> owners,
                                             std::span<const std::string_view> declared,
                                             const scene_query_profile& limits) {
    const auto is_same = [](const record_ref& a, const record_ref& b) { return compare_record_ref(a, b) == 0; };
    if (previous_ && previous_->limits == limits && std::ranges::equal(previous_->owners, owners) &&
        std::ranges::equal(previous_->declared, declared) && std::ranges::equal(previous_->queries, queries_) &&
        std::ranges::equal(previous_->lone, lone_, is_same))
        return true;
    forget_cached_resolution();
    resolution_key key{{owners.begin(), owners.end()}, {}, queries_, lone_, limits};
    key.declared.reserve(declared.size());
    for (const auto id : declared)
        key.declared.push_back(pinned({id, 0, 0}).surface_id);
    previous_.emplace(std::move(key));
    ++work_.resolutions;
    return false;
}

std::shared_ptr<const effective_product> scene_dependency_store::borrow_resolution() {
    if (!product_)
        return {};
    if (!matches(product_->files)) {
        forget_cached_resolution();
        return {};
    }
    return product_->product;
}

void scene_dependency_store::break_resolution_run() noexcept {
    forget_cached_resolution();
    previous_.reset();
}

void scene_dependency_store::remember_resolution(std::shared_ptr<const effective_product> product,
                                                 payload_capture& capture) {
    ++work_.resolved_products;
    forget_cached_resolution();
    const auto metadata = resolution_metadata();
    if (!capture.valid_ || !cache_.try_reserve(metadata))
        return;
    try {
        product_.emplace();
    } catch (const std::bad_alloc&) {
        cache_.release(metadata);
        return;
    }
    product_->product = std::move(product);
    product_->metadata = metadata;
    product_->files.swap(capture.files_);
}

std::uint64_t scene_dependency_store::resolution_metadata() const noexcept {
    if (const auto& key = previous_; key)
        return 192U + 16U * (key->owners.size() + key->declared.size()) + 32U * key->queries.size() +
               sizeof(record_ref) * key->lone.size();
    return 0;
}

std::uint64_t scene_dependency_store::cached_inventory_bytes() const noexcept {
    std::uint64_t bytes = file_source_ ? 128U + 4U * generation_.ground()->folder().size() : 0;
    for (const auto& [key, query] : native_)
        if (query.view)
            bytes += query_cache_row_bytes + query.view->retained_bytes() + 16 * query.patches.size() +
                     stamp_row_bytes * query.files.size();
    if (const auto& cached = product_; cached)
        bytes += resolution_metadata() + stamp_row_bytes * cached->files.size();
    return bytes;
}

} // namespace khaoz::worlddata::map
