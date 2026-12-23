#include "program_table.hpp"

#include "abi/last_error.hpp"
#include "abi/utf8.hpp"
#include "gfx/error.hpp"

#include <algorithm>
#include <cstring>
#include <new>
#include <set>

namespace khaoz::render {
namespace {

constexpr auto graphics_stages = KHAOZ_GPU_SHADER_VERTEX | KHAOZ_GPU_SHADER_FRAGMENT;
constexpr uint32_t spirv_magic = 0x07230203u;
constexpr size_t spirv_header_words = 5;

std::string_view text(const char* bytes, uint32_t count) {
    return count == 0 ? std::string_view{} : std::string_view{bytes, count};
}

bool valid_text(const char* bytes, uint32_t count) {
    if (bytes == nullptr && count != 0)
        return false;
    const auto view = text(bytes, count);
    return view.find('\0') == std::string_view::npos && khaoz::abi::valid_utf8(view);
}

bool valid_key(const khaoz_render_program_key& key) {
    return key.id_bytes != 0 && valid_text(key.id, key.id_bytes) && valid_text(key.variant, key.variant_bytes);
}

auto view_key(const khaoz_render_program_key& key) {
    return std::pair{text(key.id, key.id_bytes), text(key.variant, key.variant_bytes)};
}

bool valid_payload(const khaoz_gpu_shader_payload* stage, khaoz_gpu_shader_stage kind, uint32_t format) {
    if (stage == nullptr || stage->size != sizeof(*stage) || stage->version != KHAOZ_GPU_DESCRIPTOR_VERSION ||
        stage->stage != static_cast<uint32_t>(kind) || stage->kind != format || stage->precise_math > 1 ||
        stage->entry_point_bytes == 0 || stage->entry_point_bytes > KHAOZ_GPU_SHADER_ENTRY_POINT_MAX_BYTES ||
        !valid_text(stage->entry_point, stage->entry_point_bytes) || stage->bytes == nullptr ||
        stage->byte_count == 0) {
        return false;
    }
    if (format == KHAOZ_GPU_SHADER_PAYLOAD_MSL)
        return valid_text(static_cast<const char*>(stage->bytes), stage->byte_count);
    if (stage->byte_count < spirv_header_words * sizeof(uint32_t) || stage->byte_count % sizeof(uint32_t) != 0)
        return false;
    uint32_t magic{};
    std::memcpy(&magic, stage->bytes, sizeof(magic));
    return magic == spirv_magic;
}

uint32_t binding_space(uint32_t kind) {
    switch (kind) {
    case KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY:
    case KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE:
        return KHAOZ_GPU_METAL_NAMESPACE_TEXTURE;
    case KHAOZ_GPU_RESOURCE_SAMPLER:
        return KHAOZ_GPU_METAL_NAMESPACE_SAMPLER;
    default:
        return KHAOZ_GPU_METAL_NAMESPACE_BUFFER;
    }
}

bool valid_bindings(const khaoz_render_program_record& row, uint32_t stages, gfx::payload_kind format) {
    if (row.binding_count == 0)
        return true;
    if (row.bindings == nullptr)
        return false;

    std::set<std::pair<uint32_t, uint32_t>> logical_slots;
    std::set<std::pair<uint32_t, uint32_t>> metal_slots;
    return std::ranges::all_of(std::span{row.bindings, row.binding_count}, [&](const auto& binding) {
        return binding.size == sizeof(binding) && binding.version == KHAOZ_GPU_DESCRIPTOR_VERSION &&
               binding.kind <= KHAOZ_GPU_RESOURCE_SAMPLER && binding.stages != 0 && (binding.stages & ~stages) == 0 &&
               binding.metal_namespace == binding_space(binding.kind) &&
               logical_slots.emplace(binding.set, binding.binding).second &&
               (format != gfx::payload_kind::msl ||
                metal_slots.emplace(binding.metal_namespace, binding.metal_index).second);
    });
}

bool valid_workgroup(const khaoz_render_program_record& row) {
    uint32_t product = 1;
    for (const auto dimension : std::array{row.workgroup_x, row.workgroup_y, row.workgroup_z}) {
        if (dimension == 0 || product > UINT32_MAX / dimension)
            return false;
        product *= dimension;
    }
    return true;
}

bool valid_record(const khaoz_render_program_record& row, gfx::payload_kind format) {
    const auto wire_format = static_cast<uint32_t>(format);
    if (!valid_key(row.key))
        return false;
    if (row.compute != nullptr) {
        return row.vertex == nullptr && row.fragment == nullptr && valid_workgroup(row) &&
               valid_payload(row.compute, KHAOZ_GPU_SHADER_COMPUTE, wire_format) &&
               valid_bindings(row, KHAOZ_GPU_SHADER_COMPUTE, format);
    }

    return row.workgroup_x == 0 && row.workgroup_y == 0 && row.workgroup_z == 0 &&
           valid_payload(row.vertex, KHAOZ_GPU_SHADER_VERTEX, wire_format) &&
           valid_payload(row.fragment, KHAOZ_GPU_SHADER_FRAGMENT, wire_format) &&
           (format != gfx::payload_kind::msl || row.fragment->precise_math == 0) &&
           valid_bindings(row, graphics_stages, format);
}

khaoz_status refuse(khaoz_render_program_refusal& refusal, khaoz_render_reason reason, const char* diagnostic,
                    khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT) noexcept {
    refusal.render.reason = static_cast<uint32_t>(reason);
    khaoz::abi::set_last_error(diagnostic);
    return status;
}

} // namespace

program_table::stage::stage(const khaoz_gpu_shader_payload& input)
    : kind(static_cast<gfx::shader_stage>(input.stage)), format(static_cast<gfx::payload_kind>(input.kind)),
      bytes(input.byte_count), entry(input.entry_point, input.entry_point_bytes), precise(input.precise_math != 0) {
    std::memcpy(bytes.data(), input.bytes, bytes.size());
}

gfx::shader_code program_table::stage::code() const noexcept { return {kind, format, bytes, entry, precise}; }

program_table::program::program(const khaoz_render_program_record& input)
    : first(input.compute != nullptr ? *input.compute : *input.vertex),
      workgroup{input.workgroup_x, input.workgroup_y, input.workgroup_z} {
    if (input.fragment != nullptr)
        fragment.emplace(*input.fragment);
    bindings.reserve(input.binding_count);
    if (input.binding_count != 0) {
        for (const auto& binding : std::span{input.bindings, input.binding_count}) {
            bindings.push_back({binding.set, binding.binding, static_cast<gfx::resource_kind>(binding.kind),
                                static_cast<gfx::shader_stage>(binding.stages), binding.metal_index,
                                static_cast<gfx::argument_space>(binding.metal_namespace)});
        }
    }
}

khaoz_status program_table::register_programs(const khaoz_render_program_table* table,
                                              khaoz_render_program_result* results, uint32_t result_count,
                                              khaoz_render_program_refusal& refusal) {
    if (table == nullptr || table->size != sizeof(*table)) {
        refusal.render.descriptor_value = table == nullptr ? 0 : table->size;
        return refuse(refusal, KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE, "Invalid renderer program table size");
    }
    if (table->version != KHAOZ_RENDER_DESCRIPTOR_VERSION) {
        refusal.render.descriptor_value = table->version;
        return refuse(refusal, KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION, "Unsupported renderer program table version");
    }

    constexpr uint32_t eager_flag = KHAOZ_RENDER_PROGRAM_EAGER;
    const bool eager = (table->options & eager_flag) != 0;
    if ((table->options & ~eager_flag) != 0 ||
        (table->payload_kind != KHAOZ_GPU_SHADER_PAYLOAD_SPIRV &&
         table->payload_kind != KHAOZ_GPU_SHADER_PAYLOAD_MSL) ||
        (table->programs == nullptr && table->program_count != 0)) {
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_MALFORMED, "Invalid renderer program table");
    }
    if (const auto expected = static_cast<uint32_t>(format_); table->payload_kind != expected) {
        refusal.render.expected = expected;
        refusal.render.actual = table->payload_kind;
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_BACKEND_MISMATCH,
                      "The program table's shader format does not match the renderer backend");
    }
    if (result_count != (eager ? table->program_count : 0u) || (results == nullptr) != (result_count == 0)) {
        return refuse(refusal, KHAOZ_RENDER_REASON_OUTPUT_REQUIRED, "Eager registration needs one result per program");
    }

    const auto renderer_refusal = refusal;
    decltype(programs_) pending;
    const std::span rows{table->programs, table->program_count};
    for (uint32_t index = 0; index < rows.size(); ++index) {
        const auto& row = rows[index];
        refusal.program_index = index;
        refusal.program_key = row.key;
        if (!valid_record(row, format_))
            return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_MALFORMED, "Invalid renderer program record");
        const auto key = view_key(row.key);
        if (programs_.contains(key) || pending.contains(key))
            return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_DUPLICATE,
                          "The renderer program key is already registered");
        pending.try_emplace(owned_key{key}, row);
    }
    programs_.merge(pending);
    refusal = renderer_refusal;

    if (eager) {
        const std::span output{results, result_count};
        for (uint32_t index = 0; index < rows.size(); ++index) {
            const auto& key = rows[index].key;
            auto& result = output[index];
            result = {};
            auto failure = renderer_refusal;
            failure.program_index = index;
            failure.program_key = key;
            auto& entry = programs_.find(view_key(key))->second;
            if (create(entry, result.program, failure) != KHAOZ_OK)
                result.refusal = failure;
        }
    }
    return KHAOZ_OK;
}

khaoz_status program_table::resolve(const khaoz_render_program_key* key, resource_token& token,
                                    khaoz_render_program_refusal& refusal) {
    if (key != nullptr)
        refusal.program_key = *key;
    if (key == nullptr || !valid_key(*key))
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_MALFORMED, "Invalid renderer program key");

    const auto entry = programs_.find(view_key(*key));
    if (entry == programs_.end())
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN, "The renderer program key is not registered");
    return create(entry->second, token, refusal);
}

khaoz_status program_table::create(program& entry, resource_token& token,
                                   khaoz_render_program_refusal& refusal) noexcept {
    try {
        if (entry.token == 0) {
            const auto first = entry.first.code();
            if (entry.fragment.has_value()) {
                entry.token = resources_.add(device_.create_program(first, entry.fragment->code(), entry.bindings));
            } else {
                entry.token = resources_.add(device_.create_compute_program(first, entry.bindings, entry.workgroup));
            }
        }
    } catch (const gfx::error& failure) {
        refusal.gpu_status = failure.status;
        refusal.gpu_refusal = failure.refusal;
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_CREATION, "The GPU refused renderer program creation",
                      KHAOZ_ERROR_FAULTED);
    } catch (const std::bad_alloc&) {
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_HOST_ALLOCATION,
                      "Host memory was unavailable for renderer program creation", KHAOZ_ERROR_OUT_OF_MEMORY);
    } catch (...) {
        return refuse(refusal, KHAOZ_RENDER_REASON_PROGRAM_CREATION, "Renderer program creation failed internally",
                      KHAOZ_ERROR_INTERNAL);
    }
    token = entry.token;
    return KHAOZ_OK;
}

} // namespace khaoz::render

std::optional<std::span<const khaoz::render::gfx::shader_binding>>
khaoz::render::program_table::graphics_bindings(std::string_view id, std::string_view variant) const noexcept {
    const auto found = programs_.find(key_view{id, variant});
    if (found == programs_.end() || !found->second.fragment)
        return std::nullopt;
    return found->second.bindings;
}

std::optional<std::span<const khaoz::render::gfx::shader_binding>>
khaoz::render::program_table::compute_bindings(std::string_view id, std::string_view variant) const noexcept {
    const auto found = programs_.find(key_view{id, variant});
    if (found == programs_.end() || found->second.fragment)
        return std::nullopt;
    return found->second.bindings;
}
