#include "compute_pipeline.hpp"
#include "dispatch.hpp"
#include "resource_set_bind.hpp"

#include <algorithm>
#include <cstring>
#include <set>
#include <string_view>
#include <utility>

namespace khaoz::vulkan {
namespace {

using namespace gpu;

constexpr auto compute_stage = abi_u32(KHAOZ_GPU_SHADER_COMPUTE);

[[noreturn]] void refuse_entry(const khaoz_gpu_shader_payload& stage) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_SHADER_ENTRY_POINT);
    details.shader_stage = compute_stage;
    details.invalid_value = stage.entry_point_bytes;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "No literal local size for this SPIR-V compute entry"};
}

struct workgroup_dimension {
    uint32_t axis;
    uint32_t size;
    uint32_t limit;
};

[[noreturn]] void refuse_dimension(workgroup_dimension dimension) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_WORKGROUP_DIMENSION);
    details.shader_stage = compute_stage;
    details.binding = dimension.axis;
    details.invalid_value = dimension.size;
    details.limit = dimension.limit;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The compute workgroup dimension is invalid"};
}

bool is_entry(std::span<const uint32_t> words, std::string_view name) {
    const auto bytes = std::as_bytes(words);
    return name.size() < bytes.size() && bytes[name.size()] == std::byte{} &&
           std::memcmp(bytes.data(), name.data(), name.size()) == 0;
}

struct compute_execution_mode {
    uint32_t entry;
    dispatch_groups size;
};

dispatch_groups reflected_size(std::span<const uint32_t> module, const khaoz_gpu_shader_payload& stage) {
    if (module.front() != 0x07230203)
        refuse_entry(stage);

    uint32_t entry{};
    std::vector<compute_execution_mode> sizes;
    const std::string_view name{stage.entry_point, stage.entry_point_bytes};
    for (auto words = module.subspan(5); !words.empty();) {
        const auto count = words.front() >> 16u;
        if (count == 0 || count > words.size())
            refuse_entry(stage);
        const auto instruction = words.first(count);
        switch (instruction.front() & 0xffffu) {
        case 15:
            if (count >= 4 && instruction[1] == 5 && is_entry(instruction.subspan(3), name))
                entry = instruction[2];
            break;
        case 16:
            if (count == 6 && instruction[2] == 17)
                sizes.push_back({instruction[1], {instruction[3], instruction[4], instruction[5]}});
            break;
        case 71:
            if (count == 4 && instruction[2] == 11 && instruction[3] == 25)
                refuse_entry(stage);
            break;
        default:
            break;
        }
        words = words.subspan(count);
    }
    if (entry != 0) {
        for (const auto& match : sizes) {
            if (match.entry == entry)
                return match.size;
        }
    }
    refuse_entry(stage);
}

void require_workgroup(const VkPhysicalDeviceLimits& limits, const dispatch_groups& declared,
                       const dispatch_groups& reflected) {
    uint32_t invocations = 1;
    for (uint32_t axis = 0; axis < declared.size(); ++axis) {
        if (declared[axis] != reflected[axis])
            refuse_dimension({axis, declared[axis], reflected[axis]});
        const auto limit =
            std::min(limits.maxComputeWorkGroupSize[axis], limits.maxComputeWorkGroupInvocations / invocations);
        if (declared[axis] > limit)
            refuse_dimension({axis, declared[axis], limit});
        invocations *= declared[axis];
    }
}

std::shared_ptr<compute_program> make_program(device& owner, const shader_program_request& request) {
    const auto& stage = request.stages.front();
    if (stage.kind != abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_SPIRV))
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Vulkan compute requires SPIR-V");
    if (stage.precise_math != 0 && !owner.physical.shader_float_controls) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_FLOAT_CONTROLS);
        details.shader_stage = compute_stage;
        throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The adapter lacks binary32 float controls"};
    }

    shader_code code{std::vector<uint32_t>(stage.byte_count / sizeof(uint32_t)),
                     std::string(stage.entry_point, stage.entry_point_bytes), stage.precise_math != 0};
    std::memcpy(code.words.data(), stage.bytes, stage.byte_count);
    require_workgroup(owner.physical.properties.limits, request.workgroup, reflected_size(code.words, stage));

    auto program = std::make_shared<compute_program>();
    program->bindings.assign(request.bindings.begin(), request.bindings.end());
    program->shader.entry_point = code.entry_point;
    program->shader.module = owner.shader_modules.get_or_create(std::move(code));
    return program;
}

struct binding_position {
    uint32_t set;
    uint32_t binding;
};

[[noreturn]] void binding_mismatch(binding_position position) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_BINDINGS);
    details.shader_stage = compute_stage;
    details.invalid_value = position.set;
    details.binding = position.binding;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The compute program and pipeline layout differ"};
}

bool matches(const layout_binding& binding, uint32_t kind) {
    if ((binding.stages & abi_u32(VK_SHADER_STAGE_COMPUTE_BIT)) == 0)
        return false;
    switch (kind) {
    case KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER:
        return binding.type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER ||
               binding.type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
    case KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY:
        return binding.type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER && !binding.writable;
    case KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE:
        return binding.type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER && binding.writable;
    case KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY:
        return binding.type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
    case KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE:
        return binding.type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
    case KHAOZ_GPU_RESOURCE_SAMPLER:
        return binding.type == VK_DESCRIPTOR_TYPE_SAMPLER;
    default:
        return false;
    }
}

void require_bindings(const compute_program& program, const pipeline_set_layouts& layouts) {
    std::set<std::pair<uint32_t, uint32_t>> matched;
    for (const auto& row : program.bindings) {
        if (row.set >= layouts.size() || row.binding >= layouts[row.set]->bindings.size() ||
            !matches(layouts[row.set]->bindings[row.binding], row.kind)) {
            binding_mismatch({row.set, row.binding});
        }
        matched.emplace(row.set, row.binding);
    }
    for (uint32_t set = 0; set < layouts.size(); ++set) {
        for (uint32_t binding = 0; binding < layouts[set]->bindings.size(); ++binding) {
            if (!matched.contains({set, binding}))
                binding_mismatch({set, binding});
        }
    }
}

} // namespace

compute_pipeline::compute_pipeline(const VolkDeviceTable& api, VkDevice device,
                                   std::shared_ptr<const pipeline_layout> sets, VkPipelineCache cache,
                                   const shader_stage& shader)
    : layout(std::move(sets)), api_(api), device_(device) {
    const VkComputePipelineCreateInfo request{
        .sType = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO,
        .pNext = nullptr,
        .flags = 0,
        .stage = {.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                  .pNext = nullptr,
                  .flags = 0,
                  .stage = VK_SHADER_STAGE_COMPUTE_BIT,
                  .module = shader.module,
                  .pName = shader.entry_point.c_str(),
                  .pSpecializationInfo = nullptr},
        .layout = layout->handle,
        .basePipelineHandle = VK_NULL_HANDLE,
        .basePipelineIndex = -1,
    };
    check(api_.vkCreateComputePipelines(device_, cache, 1, &request, nullptr, &handle),
          {"vkCreateComputePipelines", "Could not create a compute pipeline"});
}

compute_pipeline::~compute_pipeline() { api_.vkDestroyPipeline(device_, handle, nullptr); }

void device::require_compute_recording(khaoz_gpu_handle owner, khaoz_gpu_handle commands) {
    gpu::validation_delivery::require_outside(owner);
    std::lock_guard lock(mutex);
    require_operational();
    require_recording(owner, commands);
}

khaoz_gpu_handle device::create_shader_program(khaoz_gpu_handle owner, khaoz_gpu_kind kind,
                                               const gpu::shader_program_request& request) {
    if (kind != KHAOZ_GPU_KIND_COMPUTE_PROGRAM)
        return backend_device::create_shader_program(owner, kind, request);

    gpu::validation_delivery::require_outside(owner);
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_operational();
    khaoz_gpu_handle result{};
    translate_device_loss(*this, [&] {
        auto value = create_child_unlocked(*this, lock, [&] { return make_program(*this, request); });
        result = publish_child(*this, lock, std::move(value),
                               [&](const auto& child) { return registry().add(owner, kind, child); });
    });
    return result;
}

khaoz_gpu_handle device::create_compute_pipeline(khaoz_gpu_handle owner, const gpu::compute_pipeline_request& request) {
    gpu::validation_delivery::require_outside(owner);
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_operational();
    const auto program = registry().get<compute_program>(owner, request.program, KHAOZ_GPU_KIND_COMPUTE_PROGRAM);
    const auto& limits = physical.properties.limits;
    auto binding_limits = limits;
    binding_limits.maxBoundDescriptorSets = std::min(limits.maxBoundDescriptorSets, graphics_draw_state::set_slots);
    require_pipeline_set_count(binding_limits, static_cast<uint32_t>(request.layouts.size()));
    pipeline_set_layouts layouts;
    for (const auto token : request.layouts)
        layouts.push_back(registry().get<resource_layout>(owner, token, KHAOZ_GPU_KIND_RESOURCE_LAYOUT));
    require_bindings(*program, layouts);
    require_pipeline_descriptor_limits(limits, layouts, 0);

    khaoz_gpu_handle result{};
    translate_device_loss(*this, [&] {
        auto value = create_child_unlocked(*this, lock, [&] {
            auto layout = pipeline_layouts.get_or_create(std::move(layouts));
            // A capturing device compiles without a cache, so its evidence always comes from a real compile.
            const auto cache = pipeline_capture_flags() == 0 ? cached_pipelines.get_or_create() : VK_NULL_HANDLE;
            return std::make_shared<compute_pipeline>(api, handle, std::move(layout), cache, program->shader);
        });
        result = publish_child(*this, lock, std::move(value), [&](const auto& child) {
            return registry().add(owner, KHAOZ_GPU_KIND_COMPUTE_PIPELINE, child);
        });
    });
    return result;
}

// The registry distinguishes pipeline and command handles by kind.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
void device::set_compute_pipeline(khaoz_gpu_handle owner, khaoz_gpu_handle commands, khaoz_gpu_handle pipeline) {
    gpu::validation_delivery::require_outside(owner);
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_operational();
    const command_list_lock serial(*this, lock, {owner, commands});
    auto work = require_live_recording(*this, {owner, commands});
    auto target = registry().get<compute_pipeline>(owner, pipeline, KHAOZ_GPU_KIND_COMPUTE_PIPELINE);
    while_unlocked(lock, [&] {
        const auto active = std::move(work);
        const auto bound = std::move(target);
        active->set_compute_pipeline(bound);
    });
}

void device::set_compute_resource_set(khaoz_gpu_handle owner, khaoz_gpu_handle commands,
                                      const gpu::resource_set_binding& binding) {
    gpu::validation_delivery::require_outside(owner);
    std::unique_lock lock(mutex);
    require_operational();
    const command_list_lock serial(*this, lock, {owner, commands});
    const auto list = commands_for(owner, commands);
    const auto set =
        binding.set == 0 ? nullptr : registry().get<resource_set>(owner, binding.set, KHAOZ_GPU_KIND_RESOURCE_SET);
    require_set_bind(set.get(), binding);
    require_live();
    if (list->active != nullptr && !list->sealed)
        list->active->set_compute_resource_set(binding.slot, set, binding.dynamic_offset);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The registry checks device and command-list kinds.
gpu::dispatch_groups device::compute_dispatch_limits(khaoz_gpu_handle owner, khaoz_gpu_handle commands) {
    gpu::validation_delivery::require_outside(owner);
    std::unique_lock lock(mutex);
    require_operational();
    const command_list_lock serial(*this, lock, {owner, commands});
    require_live_recording(*this, {owner, commands})->require_compute_pipeline(commands);
    const auto& limits = physical.properties.limits.maxComputeWorkGroupCount;
    return {limits[0], limits[1], limits[2]};
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The registry checks device and command-list kinds.
void device::dispatch_compute(khaoz_gpu_handle owner, khaoz_gpu_handle commands, const gpu::dispatch_groups& groups) {
    gpu::validation_delivery::require_outside(owner);
    const deliver_validation_on_exit delivery{*this};
    std::unique_lock lock(mutex);
    require_operational();
    const command_list_lock serial(*this, lock, {owner, commands});
    auto work = require_live_recording(*this, {owner, commands});
    work->require_compute_pipeline(commands);
    const auto frame = uniforms.current();
    while_unlocked(lock, [&] {
        const auto active = std::move(work);
        active->dispatch_compute(groups, frame);
    });
}

} // namespace khaoz::vulkan
