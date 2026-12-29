#include "plant_world_paint.hpp"

#include "ground_paint_source.hpp"
#include "membership_byte_sizes.hpp"

#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

plant_status paint_target(const ground_shape_view& target, const surface_patch& patch, const ground_shape_view& regions,
                          std::span<paint_coverage> paint) {
    const auto refusal = apply_compiled_world_paint(target, patch.data(), regions, paint);
    return refusal ? plant_status_of(*refusal) : plant_status::complete;
}

} // namespace

plant_world_paint::plant_world_paint(scene_acquisition_admission* admission, bool keep_sources, std::size_t* compiles)
    : admission_(admission), compiles_(compiles) {
    if (admission && keep_sources)
        storage_.emplace(*admission, this,
                         [](void* owner) noexcept { static_cast<plant_world_paint*>(owner)->forget(); });
}

plant_world_paint::~plant_world_paint() { forget(); }

void plant_world_paint::forget() noexcept {
    const std::scoped_lock lock(mutex_);
    discarded_ = true;
    sources_.reset();
}

std::optional<std::size_t> plant_world_paint::kept_faces(const effective_surface& surface, const surface_patch& patch) {
    const std::scoped_lock lock(mutex_);
    if (!sources_)
        return std::nullopt;
    const auto entry = sources_->find(&patch);
    if (entry == sources_->end() || entry->second.surface != &surface)
        return std::nullopt;
    return entry->second.geometry ? entry->second.geometry->data().faces.size() : 0;
}

std::optional<plant_status> plant_world_paint::apply_kept(const ground_shape_view& target,
                                                          const effective_surface& surface, const surface_patch& patch,
                                                          std::span<paint_coverage> paint) {
    const std::scoped_lock lock(mutex_);
    if (!sources_)
        return std::nullopt;
    const auto entry = sources_->find(&patch);
    if (entry == sources_->end() || entry->second.surface != &surface)
        return std::nullopt;
    if (entry->second.geometry)
        return paint_target(target, patch, entry->second.geometry->data(), paint);
    ground_shape_view empty{};
    empty.key = patch.data().key;
    empty.rectangle = patch.data().rectangle;
    empty.frame = surface.ground.frame;
    return paint_target(target, patch, empty, paint);
}

plant_status plant_world_paint::apply(const ground_shape_view& target, const effective_surface& source_surface,
                                      const surface_patch& patch, std::span<paint_coverage> paint) {
    std::optional<scene_acquisition_admission::workspace> work;
    std::optional<std::size_t> charged_faces;
    if (admission_) {
        work.emplace(admission_->begin());
        if (storage_)
            charged_faces = kept_faces(source_surface, patch);
        if (charged_faces) {
            work->reserve_compilation(*charged_faces, 0);
            if (*charged_faces > max_faces_per_patch)
                return plant_status::capacity_exceeded;
            // The shared admission can revoke a source between counting and clipping.
            if (const auto cached = apply_kept(target, source_surface, patch, paint))
                return *cached;
        }
    }

    auto surface = source_surface.ground;
    surface.role = static_cast<std::uint8_t>(surface_role::support_floor);
    surface.paint_priority = 0;
    const auto validated = validate_ground(surface, patch);
    if (const auto* error = std::get_if<refusal>(&validated))
        return plant_status_of(*error);
    const auto& ground = *std::get_if<validated_ground>(&validated);
    if (work && !charged_faces)
        work->reserve_compilation(static_cast<std::uint64_t>(count_faces(ground, cell_mask::all())), 0);
    if (compiles_)
        ++*compiles_;

    using workspace = scene_acquisition_admission::optional_workspace;
    constexpr std::size_t row_bytes = 64;
    constexpr std::size_t shape_bytes = 256;
    static_assert(sizeof(source_index::value_type) + membership_byte_sizes::tree_links <= row_bytes);
    static_assert(sizeof(ground_shape) <= shape_bytes);
    struct reservation {
        workspace& storage;
        std::size_t head;
        std::size_t bytes = 0;

        ~reservation() { storage.release(bytes); }
    };
    std::optional<reservation> kept;
    auto compiled = [&] {
        if (!storage_)
            return compile_ground(ground);
        {
            const std::scoped_lock lock(mutex_);
            kept.emplace(*storage_, sources_ ? 0 : membership_byte_sizes::tree_head);
        }
        return compile_ground_paint_source(ground, &*kept, [](void* owner, bool has_faces, std::size_t bytes) {
            auto& lease = *static_cast<reservation*>(owner);
            const auto charged = row_bytes + lease.head + (has_faces ? shape_bytes + bytes : 0);
            if (!lease.storage.try_reserve(charged))
                return false;
            lease.bytes = charged;
            return true;
        });
    }();
    if (const auto* error = std::get_if<refusal>(&compiled))
        return plant_status_of(*error);
    auto& shape = *std::get_if<ground_shape>(&compiled);
    const auto status = paint_target(target, patch, shape.data(), paint);
    if (status == plant_status::complete && kept && kept->bytes != 0) {
        const std::scoped_lock lock(mutex_);
        if (!discarded_) {
            try {
                auto geometry = shape.data().faces.empty() ? nullptr : std::make_unique<ground_shape>(std::move(shape));
                if (!sources_)
                    sources_.emplace();
                if (sources_->try_emplace(&patch, source{&source_surface, std::move(geometry)}).second)
                    kept->bytes = 0;
            } catch (const std::bad_alloc&) {
                if (sources_ && sources_->empty())
                    sources_.reset();
            }
        }
    }
    return status;
}

} // namespace khaoz::worlddata::map
