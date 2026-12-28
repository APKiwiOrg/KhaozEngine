#include "abi/abi_guard.hpp"
#include "asset_failure.hpp"
#include "buffer_limits.hpp"
#include "directional_shadow_pass.hpp"
#include "frame_packet.hpp"

#include "gfx/error.hpp"
#include "gfx/readback.hpp"
#include "khaoz/khaoz_render.h"
#include "point_shadow_atlases.hpp"
#include "renderer_state.hpp"
#include "temporal_count_probe.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <cstring>
#include <deque>
#include <limits>
#include <memory>
#include <mutex>

namespace {

khaoz_status refuse(khaoz_render_refusal* refusal, khaoz_status status, khaoz_render_refusal details,
                    const char* diagnostic) noexcept {
    if (refusal != nullptr)
        *refusal = details;
    khaoz::abi::set_last_error(diagnostic);
    return status;
}

uint64_t thread_token() noexcept {
    static std::atomic_uint64_t next{1};
    // An OS thread ID can be reused after the creating thread exits.
    thread_local const auto token = next.fetch_add(1, std::memory_order_relaxed);
    return token;
}

using khaoz::render::renderer_state;

khaoz_status retirement_failure(khaoz_renderer_token renderer, khaoz::render::gfx::device_handle device,
                                khaoz_render_refusal* refusal, uint32_t gpu_reason = 0) noexcept {
    khaoz_render_refusal details{};
    details.reason = KHAOZ_RENDER_REASON_RESOURCE_RETIREMENT;
    details.renderer = renderer;
    details.device = device.id();
    details.descriptor_value = gpu_reason;
    return refuse(refusal, KHAOZ_ERROR_FAULTED, details, "The renderer could not retire GPU resources");
}

class renderer_registry {
    static constexpr uint64_t tag = 0x5200000000000000ULL;
    static constexpr uint64_t tag_mask = 0xff00000000000000ULL;
    static constexpr uint32_t index_bits = 24;
    static constexpr uint32_t capacity = 1u << index_bits;

    struct slot {
        khaoz_gpu_handle device{};
        uint64_t owner_thread{};
        uint32_t generation{};
        uint32_t next_free{capacity};
        khaoz::render::prepared_frame_storage frames{};
        std::unique_ptr<renderer_state> state;
    };

  public:
    ~renderer_registry() {
        for (const auto& entry : slots_) {
            if (entry.state != nullptr) {
                entry.state->recording.abandon();
                entry.state->assets.abandon();
                entry.state->resources.abandon();
            }
        }
    }

    khaoz_status create(const khaoz_render_renderer_desc& desc, khaoz_renderer_token& renderer,
                        khaoz_render_refusal* refusal) {
        std::unique_ptr<renderer_state> state;
        try {
            state = std::make_unique<renderer_state>(desc);
            state->rigid.initialize();
            state->assets.initialize();
        } catch (const khaoz::render::gfx::error& failure) {
            state.reset();
            khaoz_render_refusal details{};
            details.reason = KHAOZ_ASSETS_REASON_GPU_FAILURE;
            details.device = desc.device;
            details.descriptor_value = failure.refusal.reason;
            return refuse(refusal, KHAOZ_ERROR_FAULTED, details, "The GPU refused a renderer default resource");
        } catch (const std::bad_alloc&) {
            state.reset();
            khaoz_render_refusal details{};
            details.reason = KHAOZ_ASSETS_REASON_HOST_ALLOCATION;
            details.device = desc.device;
            return refuse(refusal, KHAOZ_ERROR_OUT_OF_MEMORY, details,
                          "The renderer could not allocate its default resources");
        }
        std::lock_guard lock(mutex_);
        auto index = free_;
        if (index == capacity) {
            if (slots_.size() == capacity) {
                return refuse(refusal, KHAOZ_ERROR_OUT_OF_MEMORY, {}, "The renderer token namespace is exhausted");
            }
            index = static_cast<uint32_t>(slots_.size());
            slots_.emplace_back();
        } else {
            free_ = slots_[index].next_free;
        }
        auto& entry = slots_[index];
        entry.device = desc.device;
        entry.owner_thread = thread_token();
        entry.state = std::move(state);
        renderer = tag | (uint64_t{++entry.generation} << index_bits) | index;
        return KHAOZ_OK;
    }

    khaoz_status destroy(khaoz_renderer_token renderer, khaoz_render_refusal* refusal) {
        return with_owner(renderer, refusal, [&](slot& entry) -> khaoz_status {
            try {
                if (!entry.state->resources.drain())
                    return retirement_failure(renderer, entry.state->gpu.borrow(), refusal);
                entry.state->assets.clear_completed();
            } catch (const khaoz::render::gfx::error& failure) {
                return retirement_failure(renderer, entry.state->gpu.borrow(), refusal, failure.refusal.reason);
            }

            std::lock_guard lock(mutex_);
            entry.frames = {};
            entry.state.reset();
            entry.device = 0;
            if (entry.generation != std::numeric_limits<uint32_t>::max()) {
                entry.next_free = free_;
                free_ = static_cast<uint32_t>(renderer & (capacity - 1u));
            }
            return KHAOZ_OK;
        });
    }

    khaoz_status with_owner(khaoz_renderer_token renderer, khaoz_render_refusal* refusal, auto&& operation) {
        slot* entry{};
        {
            std::lock_guard lock(mutex_);
            if (const auto status = find_owner(renderer, refusal, entry); status != KHAOZ_OK)
                return status;
        }
        // Deque growth preserves the slot address, and only this thread can use or release this live renderer.
        return operation(*entry);
    }

  private:
    khaoz_status find_owner(khaoz_renderer_token renderer, khaoz_render_refusal* refusal, slot*& entry) {
        khaoz_render_refusal details{};
        details.renderer = renderer;
        if (renderer != 0 && (renderer & tag_mask) != tag) {
            details.reason = KHAOZ_RENDER_REASON_RENDERER_KIND;
            return refuse(refusal, KHAOZ_ERROR_WRONG_KIND, details, "The token has the wrong kind for a renderer");
        }

        const auto index = static_cast<uint32_t>(renderer & (capacity - 1u));
        const auto generation = static_cast<uint32_t>(renderer >> index_bits);
        if (index >= slots_.size() || slots_[index].device == 0 || slots_[index].generation != generation) {
            details.reason = KHAOZ_RENDER_REASON_RENDERER_STALE;
            return refuse(refusal, KHAOZ_ERROR_STALE_HANDLE, details,
                          "The renderer token is invalid or has been released");
        }
        if (slots_[index].owner_thread != thread_token()) {
            details.reason = KHAOZ_RENDER_REASON_WRONG_THREAD;
            details.device = slots_[index].device;
            return refuse(refusal, KHAOZ_ERROR_WRONG_OWNER, details,
                          "The renderer must be used on its creating thread");
        }
        entry = &slots_[index];
        return KHAOZ_OK;
    }

    std::mutex mutex_;
    std::deque<slot> slots_;
    uint32_t free_{capacity};
};

renderer_registry& registry() {
    static renderer_registry value;
    return value;
}

khaoz_status validate_device(khaoz_gpu_handle device, khaoz_render_refusal* refusal, khaoz_renderer_token renderer = 0,
                             khaoz_gpu_device_info* described = nullptr) {
    khaoz_gpu_device_info_v3 info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal gpu_refusal{};
    const auto status = khaoz_gpu_device_describe_v3(device, &info, &gpu_refusal);
    if (status == KHAOZ_OK && info.legacy.device_lost == 0) {
        if (described != nullptr)
            *described = info.legacy;
        return KHAOZ_OK;
    }
    khaoz_render_refusal details{};
    details.device = device;
    details.renderer = renderer;
    if (gpu_refusal.reason == KHAOZ_GPU_REASON_STALE) {
        details.reason = KHAOZ_RENDER_REASON_DEVICE_STALE;
        return refuse(refusal, KHAOZ_ERROR_STALE_HANDLE, details,
                      "The renderer's GPU device token is invalid or has been released");
    }
    if (gpu_refusal.reason == KHAOZ_GPU_REASON_KIND) {
        details.reason = KHAOZ_RENDER_REASON_DEVICE_KIND;
        return refuse(refusal, KHAOZ_ERROR_WRONG_KIND, details, "The renderer requires a GPU device token");
    }
    details.reason = KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE;
    return refuse(refusal, KHAOZ_ERROR_FAULTED, details, "The renderer's GPU device is unavailable");
}

khaoz_status copy_recorded_texture(khaoz::render::recorded_diagnostics_copy output, khaoz_render_refusal& details,
                                   const auto& read_pixels) {
    details.descriptor_value = output.kind;
    if (output.destination == nullptr && output.capacity == 0)
        return KHAOZ_OK;
    if (output.destination == nullptr || output.capacity < output.size) {
        details.reason = KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY;
        details.expected = output.size;
        details.actual = output.destination == nullptr ? 0 : output.capacity;
        khaoz::abi::set_last_error("The recorded texture destination is too small");
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }

    const auto check_device = [&] {
        const auto status = validate_device(details.device, &details, details.renderer);
        details.descriptor_value = output.kind;
        return status;
    };
    if (const auto status = check_device(); status != KHAOZ_OK)
        return status;
    try {
        const auto pixels = read_pixels();
        std::memcpy(output.destination, pixels.data(), pixels.size());
        return KHAOZ_OK;
    } catch (const khaoz::render::gfx::error& failure) {
        if (const auto status = check_device(); status != KHAOZ_OK)
            return status;
        details.reason = KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE;
        details.descriptor_value = failure.refusal.reason;
        khaoz::abi::set_last_error("The GPU refused recorded texture readback");
        return failure.status;
    }
}

khaoz_status copy_recorded_lut(khaoz::render::gfx::device gpu, const khaoz::render::recorded_lut& lut,
                               khaoz::render::recorded_diagnostics_copy output, khaoz_render_refusal& details) {
    if (lut.texture.id() == 0)
        return KHAOZ_OK;
    using enum khaoz::render::gfx::pixel_format;
    const auto& image = lut.description;
    const auto format = image.format;
    const auto texel_bytes = format == rgba16_float ? 8U : format == r8_unorm ? 1U : 4U;
    uint32_t texels{};
    for (uint32_t level = 0; level < image.mip_levels; ++level)
        texels += std::max(image.width >> level, 1U) * std::max(image.height >> level, 1U);
    output.size = image.array_layers * texels * texel_bytes;
    return copy_recorded_texture(output, details, [&] {
        if (format == r32_float || format == d32_float_s8_uint)
            return khaoz::render::gfx::read_r32(gpu, lut.texture, lut.description);
        if (format == rg16_float)
            return khaoz::render::gfx::read_rg16(gpu, lut.texture, lut.description);
        if (format == r8_unorm)
            return khaoz::render::gfx::read_r8(gpu, lut.texture, lut.description);
        return khaoz::render::gfx::read_rgba(gpu, lut.texture, lut.description);
    });
}

khaoz_status copy_recorded_buffer(khaoz::render::gfx::device gpu, const khaoz::render::recorded_buffer& source,
                                  khaoz::render::recorded_diagnostics_copy output, khaoz_render_refusal& details) {
    if (source.buffer.id() == 0)
        return KHAOZ_OK;
    output.size = source.size_bytes;
    return copy_recorded_texture(
        output, details, [&] { return khaoz::render::gfx::read_buffer(gpu, source.buffer, source.size_bytes); });
}

khaoz_status copy_temporal_counts(khaoz::render::gfx::device gpu, const khaoz::render::temporal_count_grid& grid,
                                  khaoz::render::recorded_diagnostics_copy output, khaoz_render_refusal& details) {
    using payload = std::array<std::byte, sizeof(khaoz_render_temporal_counts)>;
    output.size = static_cast<uint32_t>(sizeof(payload));
    return copy_recorded_texture(output, details, [&] { return std::bit_cast<payload>(grid.read(gpu)); });
}

khaoz_status with_program_owner(khaoz_renderer_token renderer, khaoz_render_program_refusal* refusal,
                                auto&& operation) {
    if (refusal != nullptr)
        *refusal = {};
    khaoz_render_program_refusal failure{};
    failure.program_index = KHAOZ_RENDER_NO_PROGRAM_INDEX;
    const auto status = registry().with_owner(renderer, &failure.render, [&](auto& entry) {
        if (const auto validation = validate_device(entry.device, &failure.render, renderer); validation != KHAOZ_OK)
            return validation;
        failure.render.renderer = renderer;
        failure.render.device = entry.device;
        return operation(entry.state->programs, failure);
    });
    if (status != KHAOZ_OK && refusal != nullptr)
        *refusal = failure;
    return status;
}

bool valid_host_outputs(const khaoz_render_renderer_desc& desc) {
    const auto color_format = [](uint32_t format) {
        return format <= KHAOZ_GPU_FORMAT_RGBA32_FLOAT && format != KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT &&
               format != KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT;
    };
    return desc.host_color_count > 0 && desc.host_color_count <= KHAOZ_RENDER_MAX_HOST_COLORS &&
           std::ranges::all_of(std::span{desc.host_color_formats}.first(desc.host_color_count), color_format) &&
           (desc.host_depth_format == KHAOZ_RENDER_NO_DEPTH ||
            desc.host_depth_format == KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT ||
            desc.host_depth_format == KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT) &&
           std::has_single_bit(desc.host_sample_count) && desc.host_sample_count <= 64;
}

} // namespace

khaoz_status khaoz::render::resolve_renderer(khaoz_renderer_token renderer, renderer_state*& state,
                                             khaoz_render_refusal* refusal) {
    state = nullptr;
    return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
        if (const auto status = validate_device(entry.device, refusal, renderer); status != KHAOZ_OK)
            return status;
        state = entry.state.get();
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_render_renderer_create(const khaoz_render_renderer_desc* desc,
                                                     khaoz_renderer_token* renderer, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (renderer == nullptr) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                          "A renderer token output pointer is required");
        }
        *renderer = 0;
        uint32_t size{};
        if (desc != nullptr)
            std::memcpy(&size, desc, sizeof(size));
        if (size != sizeof(khaoz_render_renderer_desc)) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE;
            details.descriptor_value = size;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "Invalid renderer descriptor size");
        }
        if (desc->version != KHAOZ_RENDER_DESCRIPTOR_VERSION) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION;
            details.descriptor_value = desc->version;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "Unsupported renderer descriptor version");
        }
        if (desc->backend != KHAOZ_GPU_BACKEND_VULKAN && desc->backend != KHAOZ_GPU_BACKEND_METAL) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_DESCRIPTOR_BACKEND;
            details.descriptor_value = desc->backend;
            details.device = desc->device;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "Unsupported renderer backend");
        }
        if (const auto status = validate_device(desc->device, refusal); status != KHAOZ_OK)
            return status;
        if (!valid_host_outputs(*desc)) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_HOST_OUTPUT_DESCRIPTION;
            details.device = desc->device;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                          "The renderer requires valid host color, depth and sample declarations");
        }
        return registry().create(*desc, *renderer, refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_render_renderer_destroy(khaoz_renderer_token renderer, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&] {
        if (refusal != nullptr)
            *refusal = {};
        return registry().destroy(renderer, refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_render_prepare(khaoz_renderer_token renderer, const void* packet, uint32_t packet_size,
                                             khaoz_render_prepare_results* results, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (results == nullptr) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
            details.renderer = renderer;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                          "A renderer prepare output pointer is required");
        }
        *results = {};
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            if (const auto status = validate_device(entry.device, refusal, renderer); status != KHAOZ_OK)
                return status;
            khaoz::render::frame_packet frame{};
            khaoz_render_refusal failure{};
            failure.renderer = renderer;
            const khaoz::render::skinned_mesh_lookup skins{
                &entry.state->assets,
                [](const void* context, uint64_t key) noexcept -> std::optional<khaoz::render::skinned_mesh_facts> {
                    const auto mesh =
                        static_cast<const khaoz::render::asset_store*>(context)->skinned_mesh_for_packet(key);
                    if (!mesh)
                        return std::nullopt;
                    return khaoz::render::skinned_mesh_facts{mesh->bone_count, mesh->alpha_cutoff, mesh->bounds,
                                                             mesh->rest};
                }};
            const auto foliage = entry.state->assets.foliage().lookup();
            if (!khaoz::render::read_frame_packet(packet, packet_size, frame, failure, skins, foliage))
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, failure, "The renderer frame packet is invalid");
            frame.water_fields = entry.state->assets.water_fields().lookup();
            frame.interior_fields = entry.state->assets.interior_fields().lookup();
            frame.caustic_atlas_layers = entry.state->recording.caustic_layers();
            frame.outline_meshes = entry.state->assets.outline_meshes(skins);
            frame.foliage_batches = foliage;

            try {
                entry.state->resources.collect();
            } catch (const khaoz::render::gfx::error& error) {
                return retirement_failure(renderer, entry.state->gpu.borrow(), refusal, error.refusal.reason);
            }
            const auto backend = entry.state->programs.declared_format() == khaoz::render::gfx::payload_kind::msl
                                     ? KHAOZ_GPU_BACKEND_METAL
                                     : KHAOZ_GPU_BACKEND_VULKAN;
            const khaoz::render::mesh_material_lookup lookup{
                &entry.state->assets, [](const void* context, uint64_t key) noexcept {
                    const auto mesh = static_cast<const khaoz::render::asset_store*>(context)->mesh_for_packet(key);
                    return mesh ? mesh->material : khaoz::render::rigid_material_image{};
                }};
            const auto grade = khaoz::render::staged_grade(*entry.state, frame.post);
            entry.frames.prepare(frame, backend, lookup, grade.look != 0 && !grade.failure,
                                 entry.state->recording.scene_for(frame, skins));
            *results = entry.frames.current().results;
            return KHAOZ_OK;
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_copy_packed_image(khaoz_renderer_token renderer, void* destination,
                                                       uint32_t capacity, uint32_t* size, uint32_t kind,
                                                       khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (size == nullptr) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
            details.renderer = renderer;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "A packed image size output is required");
        }
        *size = 0;
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            khaoz_render_refusal details{};
            details.renderer = renderer;
            details.device = entry.device;
            details.descriptor_value = kind;
            const auto& frame = entry.frames.current();
            if (frame.results.block_count == 0) {
                details.reason = KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "The renderer has no prepared frame");
            }

            std::span<const std::byte> image;
            if (!frame.images.image(kind, image)) {
                details.reason = KHAOZ_RENDER_REASON_PACKED_IMAGE_KIND;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "The packed image kind is unknown");
            }
            if (!khaoz::render::copy_payload(image, destination, capacity, *size)) {
                details.reason = KHAOZ_RENDER_REASON_PACKED_IMAGE_CAPACITY;
                details.expected = image.size();
                details.actual = destination == nullptr ? 0 : capacity;
                return refuse(refusal, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, details,
                              "The packed image destination is too small");
            }
            return KHAOZ_OK;
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_copy_recorded_diagnostics(khaoz_renderer_token renderer, void* destination,
                                                               uint32_t capacity, uint32_t* size, uint32_t kind,
                                                               khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (size == nullptr) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
            details.renderer = renderer;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                          "A recorded diagnostics size output is required");
        }
        *size = 0;
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            khaoz_render_refusal details{};
            details.renderer = renderer;
            details.device = entry.device;
            const khaoz::render::recorded_diagnostics_copy output{destination, capacity, kind, *size};
            const auto& recording = entry.state->recording;
            const auto status = [&] {
                if (const auto lut = recording.atmosphere_lut(kind))
                    return copy_recorded_lut(entry.state->gpu, *lut, output, details);
                if (const auto atlas = recording.cascade_atlas(kind))
                    return copy_recorded_lut(entry.state->gpu, *atlas, output, details);
                if (const auto image = recording.recorded_image(kind))
                    return copy_recorded_lut(entry.state->gpu, *image, output, details);
                if (const auto foam = recording.ocean_foam(kind))
                    return copy_recorded_buffer(entry.state->gpu, *foam, output, details);
                if (const auto counts = recording.armed_counts(kind))
                    return copy_temporal_counts(entry.state->gpu, *counts, output, details);
                return recording.copy_diagnostics(output, details);
            }();
            if (status != KHAOZ_OK && refusal != nullptr)
                *refusal = details;
            return status;
        });
    });
}

// The C ABI fixes the opaque handle order and validates token kinds before their use.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status KHAOZ_CALL khaoz_render_record(khaoz_renderer_token renderer, khaoz_gpu_handle commands,
                                            khaoz_gpu_handle target, uint32_t flags,
                                            khaoz_render_record_results* results, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (results == nullptr) {
            khaoz_render_refusal details{};
            details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
            details.renderer = renderer;
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                          "A renderer record output pointer is required");
        }
        *results = {};
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            khaoz_gpu_device_info device{};
            if (const auto status = validate_device(entry.device, refusal, renderer, &device); status != KHAOZ_OK)
                return status;
            khaoz_render_refusal details{};
            details.device = entry.device;
            details.renderer = renderer;
            const auto& frame = entry.frames.current();
            if (frame.results.block_count == 0) {
                details.reason = KHAOZ_RENDER_REASON_FRAME_NOT_PREPARED;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "Prepare a frame before recording it");
            }
            // The host can release the field after the preparation, and no shader may read a window without it.
            const auto& interiors = entry.state->assets.interior_fields();
            if (const auto field = frame.images.interior.field; field != 0 && interiors.texels(field).id() == 0)
                entry.frames.drop_interior_cut();
            details.feature = frame.first_unported_feature(device.max_color_attachments);
            if (details.feature != 0) {
                details.reason = KHAOZ_RENDER_REASON_FEATURE_UNPORTED;
                return refuse(refusal, KHAOZ_ERROR_UNSUPPORTED, details,
                              "The frame requires an unported renderer feature");
            }
            if (const auto& unposable = frame.images.unposable()) {
                details.reason = KHAOZ_RENDER_REASON_SKIN_BONE_INDEX;
                details.descriptor_value = unposable->vertex;
                details.expected = KHAOZ_RENDER_MAX_SKIN_BONES;
                details.actual = unposable->mesh_key;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                              "A skin the CPU deforms needs a bone past its palette");
            }
            try {
                *results =
                    entry.state->recording.record(*entry.state, frame, khaoz::render::gfx::command_handle{commands},
                                                  khaoz::render::gfx::framebuffer_handle{target},
                                                  (flags & KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS) != 0);
                entry.frames.note_recorded(entry.state->recording.recorded_temporal(),
                                           entry.state->recording.ambient_occlusion_refused());
                return KHAOZ_OK;
            } catch (const khaoz::render::gfx::error& failure) {
                details.reason = KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE;
                details.descriptor_value = failure.refusal.reason;
                details.expected = target;
                details.actual = commands;
                return refuse(refusal, KHAOZ_ERROR_FAULTED, details, "The GPU refused a native recording command");
            } catch (const khaoz::render::frame_program_failure& failure) {
                details.reason = failure.refusal.render.reason;
                details.descriptor_value = failure.refusal.gpu_refusal.reason;
                return refuse(refusal, failure.status, details, failure.what());
            } catch (const khaoz::render::asset_failure& failure) {
                details.reason = failure.reason;
                return refuse(refusal, failure.status, details, failure.what());
            }
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_configure_shadow_layout(khaoz_renderer_token renderer,
                                                             const khaoz_render_shadow_layout* layout,
                                                             khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            if (const auto status = validate_device(entry.device, refusal, renderer); status != KHAOZ_OK)
                return status;
            khaoz_render_refusal details{};
            details.device = entry.device;
            details.renderer = renderer;
            if (layout == nullptr || !khaoz::render::valid_shadow_layout(*layout)) {
                details.reason = KHAOZ_RENDER_REASON_SHADOW_LAYOUT;
                if (layout != nullptr) {
                    details.expected = layout->resolution;
                    details.actual = layout->cascade_count;
                }
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                              "The directional shadow layout is invalid");
            }
            try {
                entry.state->recording.configure_shadow_layout(*entry.state, *layout);
                return KHAOZ_OK;
            } catch (const khaoz::render::gfx::error& failure) {
                details.reason = KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE;
                details.descriptor_value = failure.refusal.reason;
                return refuse(refusal, failure.status, details, "The GPU refused the directional shadow layout");
            }
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_begin_point_shadows(khaoz_renderer_token renderer,
                                                         const khaoz_render_point_shadow_settings* settings,
                                                         khaoz_render_point_shadow_layout* layout,
                                                         khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (layout != nullptr)
            *layout = {};
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            if (const auto status = validate_device(entry.device, refusal, renderer); status != KHAOZ_OK)
                return status;
            khaoz_render_refusal details{};
            details.renderer = renderer;
            details.device = entry.device;
            if (layout == nullptr) {
                details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                              "A point shadow layout output is required");
            }
            if (settings == nullptr || !khaoz::render::valid_point_shadow_settings(*settings)) {
                details.reason = KHAOZ_RENDER_REASON_SHADOW_LAYOUT;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details, "The point shadow settings are invalid");
            }
            try {
                *layout = entry.state->recording.configure_point_shadows(*entry.state, *settings);
                return KHAOZ_OK;
            } catch (const khaoz::render::gfx::error& failure) {
                details.reason = KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE;
                details.descriptor_value = failure.refusal.reason;
                return refuse(refusal, failure.status, details, "The GPU refused the point shadow frame boundary");
            } catch (const khaoz::render::frame_program_failure& failure) {
                details.reason = failure.refusal.render.reason;
                details.descriptor_value = failure.refusal.gpu_refusal.reason;
                return refuse(refusal, failure.status, details, failure.what());
            }
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_copy_point_shadow_atlas(khaoz_renderer_token renderer, void* destination,
                                                             uint32_t capacity, uint32_t* size, uint32_t transient,
                                                             khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (size != nullptr)
            *size = 0;
        return registry().with_owner(renderer, refusal, [&](auto& entry) -> khaoz_status {
            khaoz_render_refusal details{};
            details.renderer = renderer;
            details.device = entry.device;
            details.descriptor_value = transient;
            if (size == nullptr) {
                details.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
                return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, details,
                              "A point shadow atlas size output is required");
            }
            const auto* atlas = entry.state->recording.point_atlas(transient != 0);
            if (atlas == nullptr || !atlas->cleared)
                return KHAOZ_OK;
            *size = atlas->width() * atlas->height() * 4U;
            namespace gfx = khaoz::render::gfx;
            const auto status = copy_recorded_texture({destination, capacity, transient, *size}, details, [&] {
                return gfx::read_r32(
                    entry.state->gpu, atlas->color.borrow(),
                    {atlas->width(), atlas->height(), gfx::pixel_format::r32_float, gfx::texture_usage::render_target});
            });
            if (status != KHAOZ_OK && refusal != nullptr)
                *refusal = details;
            return status;
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_programs_register(khaoz_renderer_token renderer,
                                                       const khaoz_render_program_table* table,
                                                       khaoz_render_program_result* results, uint32_t result_count,
                                                       khaoz_render_program_refusal* refusal) {
    return khaoz::abi::guard([&] {
        return with_program_owner(renderer, refusal, [&](auto& programs, auto& failure) {
            return programs.register_programs(table, results, result_count, failure);
        });
    });
}

khaoz_status KHAOZ_CALL khaoz_render_program_resolve(khaoz_renderer_token renderer, const khaoz_render_program_key* key,
                                                     khaoz_render_resource_token* program,
                                                     khaoz_render_program_refusal* refusal) {
    return khaoz::abi::guard([&] {
        if (program != nullptr)
            *program = 0;
        return with_program_owner(renderer, refusal, [&](auto& programs, auto& failure) -> khaoz_status {
            if (program == nullptr) {
                failure.render.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED;
                khaoz::abi::set_last_error("A renderer program token output pointer is required");
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            }
            return programs.resolve(key, *program, failure);
        });
    });
}
