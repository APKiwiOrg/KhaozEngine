#pragma once

#include "khaoz/khaoz_gpu.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string_view>
#include <type_traits>

namespace khaoz::render::gfx {

using token = uint64_t;

enum class object_kind : uint8_t {
    device = KHAOZ_GPU_KIND_DEVICE,
    buffer = KHAOZ_GPU_KIND_BUFFER,
    commands = KHAOZ_GPU_KIND_COMMANDS,
    fence = KHAOZ_GPU_KIND_FENCE,
    texture = KHAOZ_GPU_KIND_TEXTURE,
    sampler = KHAOZ_GPU_KIND_SAMPLER,
    program = KHAOZ_GPU_KIND_SHADER_PROGRAM,
    compute_program = KHAOZ_GPU_KIND_COMPUTE_PROGRAM,
    resource_layout = KHAOZ_GPU_KIND_RESOURCE_LAYOUT,
    resource_set = KHAOZ_GPU_KIND_RESOURCE_SET,
    pipeline = KHAOZ_GPU_KIND_GRAPHICS_PIPELINE,
    compute_pipeline = KHAOZ_GPU_KIND_COMPUTE_PIPELINE,
    framebuffer = KHAOZ_GPU_KIND_FRAMEBUFFER
};

template <object_kind Kind> class borrowed_handle {
  public:
    constexpr borrowed_handle() noexcept = default;
    explicit constexpr borrowed_handle(token id) noexcept : id_(id) {}

    [[nodiscard]] constexpr token id() const noexcept { return id_; }

  private:
    token id_{};
};

using device_handle = borrowed_handle<object_kind::device>;
using buffer_handle = borrowed_handle<object_kind::buffer>;
using command_handle = borrowed_handle<object_kind::commands>;
using fence_handle = borrowed_handle<object_kind::fence>;
using texture_handle = borrowed_handle<object_kind::texture>;
using sampler_handle = borrowed_handle<object_kind::sampler>;
using program_handle = borrowed_handle<object_kind::program>;
using compute_program_handle = borrowed_handle<object_kind::compute_program>;
using layout_handle = borrowed_handle<object_kind::resource_layout>;
using set_handle = borrowed_handle<object_kind::resource_set>;
using pipeline_handle = borrowed_handle<object_kind::pipeline>;
using compute_pipeline_handle = borrowed_handle<object_kind::compute_pipeline>;
using framebuffer_handle = borrowed_handle<object_kind::framebuffer>;

enum class buffer_usage : uint8_t {
    vertex = KHAOZ_GPU_BUFFER_VERTEX,
    index = KHAOZ_GPU_BUFFER_INDEX,
    uniform = KHAOZ_GPU_BUFFER_UNIFORM,
    structured_read = KHAOZ_GPU_BUFFER_STRUCTURED_READ,
    structured_write = KHAOZ_GPU_BUFFER_STRUCTURED_WRITE,
    indirect = KHAOZ_GPU_BUFFER_INDIRECT,
    dynamic = KHAOZ_GPU_BUFFER_DYNAMIC,
    staging = KHAOZ_GPU_BUFFER_STAGING
};

enum class texture_usage : uint8_t {
    sampled = KHAOZ_GPU_TEXTURE_SAMPLED,
    render_target = KHAOZ_GPU_TEXTURE_RENDER_TARGET,
    depth_stencil = KHAOZ_GPU_TEXTURE_DEPTH_STENCIL,
    staging = KHAOZ_GPU_TEXTURE_STAGING,
    cubemap = KHAOZ_GPU_TEXTURE_CUBEMAP,
    generate_mipmaps = KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS,
    storage = KHAOZ_GPU_TEXTURE_STORAGE
};

enum class pixel_format : uint8_t {
    rgba8_unorm = KHAOZ_GPU_FORMAT_RGBA8_UNORM,
    r32_float = KHAOZ_GPU_FORMAT_R32_FLOAT,
    d32_float_s8_uint = KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT,
    d24_unorm_s8_uint = KHAOZ_GPU_FORMAT_D24_UNORM_S8_UINT,
    r8_unorm = KHAOZ_GPU_FORMAT_R8_UNORM,
    bgra8_unorm = KHAOZ_GPU_FORMAT_BGRA8_UNORM,
    rgba16_float = KHAOZ_GPU_FORMAT_RGBA16_FLOAT,
    rg16_float = KHAOZ_GPU_FORMAT_RG16_FLOAT,
    rgba32_float = KHAOZ_GPU_FORMAT_RGBA32_FLOAT
};

enum class sampler_filter : uint8_t {
    point = KHAOZ_GPU_FILTER_POINT,
    linear = KHAOZ_GPU_FILTER_LINEAR,
    anisotropic = KHAOZ_GPU_FILTER_ANISOTROPIC
};

enum class sampler_address : uint8_t {
    wrap = KHAOZ_GPU_ADDRESS_WRAP,
    mirror = KHAOZ_GPU_ADDRESS_MIRROR,
    clamp = KHAOZ_GPU_ADDRESS_CLAMP,
    border = KHAOZ_GPU_ADDRESS_BORDER
};

enum class resource_kind : uint8_t {
    uniform_buffer = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
    structured_read = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
    structured_write = KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE,
    sampled_texture = KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
    storage_texture = KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE,
    sampler = KHAOZ_GPU_RESOURCE_SAMPLER
};

enum class shader_stage : uint8_t {
    vertex = KHAOZ_GPU_SHADER_VERTEX,
    geometry = KHAOZ_GPU_SHADER_GEOMETRY,
    tessellation_control = KHAOZ_GPU_SHADER_TESSELLATION_CONTROL,
    tessellation_evaluation = KHAOZ_GPU_SHADER_TESSELLATION_EVALUATION,
    fragment = KHAOZ_GPU_SHADER_FRAGMENT,
    compute = KHAOZ_GPU_SHADER_COMPUTE
};

enum class payload_kind : uint8_t { spirv = KHAOZ_GPU_SHADER_PAYLOAD_SPIRV, msl = KHAOZ_GPU_SHADER_PAYLOAD_MSL };

enum class argument_space : uint8_t {
    buffer = KHAOZ_GPU_METAL_NAMESPACE_BUFFER,
    texture = KHAOZ_GPU_METAL_NAMESPACE_TEXTURE,
    sampler = KHAOZ_GPU_METAL_NAMESPACE_SAMPLER
};

template <typename E>
    requires(std::is_same_v<E, buffer_usage> || std::is_same_v<E, texture_usage> || std::is_same_v<E, shader_stage>)
constexpr E operator|(E left, E right) noexcept {
    return static_cast<E>(static_cast<uint32_t>(left) | static_cast<uint32_t>(right));
}

enum class topology : uint8_t {
    triangle_list = KHAOZ_GPU_TOPOLOGY_TRIANGLE_LIST,
    triangle_strip = KHAOZ_GPU_TOPOLOGY_TRIANGLE_STRIP,
    line_list = KHAOZ_GPU_TOPOLOGY_LINE_LIST,
    line_strip = KHAOZ_GPU_TOPOLOGY_LINE_STRIP,
    point_list = KHAOZ_GPU_TOPOLOGY_POINT_LIST
};

enum class vertex_format : uint8_t {
    float1 = KHAOZ_GPU_VERTEX_FORMAT_FLOAT1,
    float2 = KHAOZ_GPU_VERTEX_FORMAT_FLOAT2,
    float3 = KHAOZ_GPU_VERTEX_FORMAT_FLOAT3,
    float4 = KHAOZ_GPU_VERTEX_FORMAT_FLOAT4
};

enum class cull_mode : uint8_t { back = KHAOZ_GPU_CULL_BACK, front = KHAOZ_GPU_CULL_FRONT, none = KHAOZ_GPU_CULL_NONE };

enum class fill_mode : uint8_t { solid = KHAOZ_GPU_FILL_SOLID, wireframe = KHAOZ_GPU_FILL_WIREFRAME };

enum class front_face : uint8_t {
    clockwise = KHAOZ_GPU_FRONT_FACE_CLOCKWISE,
    counter_clockwise = KHAOZ_GPU_FRONT_FACE_COUNTER_CLOCKWISE
};

enum class compare : uint8_t {
    never = KHAOZ_GPU_COMPARE_NEVER,
    less = KHAOZ_GPU_COMPARE_LESS,
    equal = KHAOZ_GPU_COMPARE_EQUAL,
    less_equal = KHAOZ_GPU_COMPARE_LESS_EQUAL,
    greater = KHAOZ_GPU_COMPARE_GREATER,
    not_equal = KHAOZ_GPU_COMPARE_NOT_EQUAL,
    greater_equal = KHAOZ_GPU_COMPARE_GREATER_EQUAL,
    always = KHAOZ_GPU_COMPARE_ALWAYS
};

enum class blend_factor : uint8_t {
    zero = KHAOZ_GPU_BLEND_FACTOR_ZERO,
    one = KHAOZ_GPU_BLEND_FACTOR_ONE,
    source_color = KHAOZ_GPU_BLEND_FACTOR_SOURCE_COLOR,
    inverse_source_color = KHAOZ_GPU_BLEND_FACTOR_INVERSE_SOURCE_COLOR,
    source_alpha = KHAOZ_GPU_BLEND_FACTOR_SOURCE_ALPHA,
    inverse_source_alpha = KHAOZ_GPU_BLEND_FACTOR_INVERSE_SOURCE_ALPHA,
    destination_color = KHAOZ_GPU_BLEND_FACTOR_DESTINATION_COLOR,
    inverse_destination_color = KHAOZ_GPU_BLEND_FACTOR_INVERSE_DESTINATION_COLOR,
    destination_alpha = KHAOZ_GPU_BLEND_FACTOR_DESTINATION_ALPHA,
    inverse_destination_alpha = KHAOZ_GPU_BLEND_FACTOR_INVERSE_DESTINATION_ALPHA,
    constant = KHAOZ_GPU_BLEND_FACTOR_CONSTANT,
    inverse_constant = KHAOZ_GPU_BLEND_FACTOR_INVERSE_CONSTANT
};

enum class blend_operation : uint8_t {
    add = KHAOZ_GPU_BLEND_OPERATION_ADD,
    subtract = KHAOZ_GPU_BLEND_OPERATION_SUBTRACT,
    reverse_subtract = KHAOZ_GPU_BLEND_OPERATION_REVERSE_SUBTRACT,
    minimum = KHAOZ_GPU_BLEND_OPERATION_MINIMUM,
    maximum = KHAOZ_GPU_BLEND_OPERATION_MAXIMUM
};

enum class index_format : uint8_t { uint16 = KHAOZ_GPU_INDEX_UINT16, uint32 = KHAOZ_GPU_INDEX_UINT32 };

struct texture_desc {
    uint32_t width;
    uint32_t height;
    pixel_format format;
    texture_usage usage;
    uint32_t mip_levels{1};
    uint32_t array_layers{1};
    uint32_t sample_count{1};
    bool is_array{};

    bool operator==(const texture_desc&) const = default;
};

struct texture_region {
    uint32_t width;
    uint32_t height;
    uint32_t x{};
    uint32_t y{};
    uint32_t mip_level{};
    uint32_t array_layer{};
};

struct texture_copy {
    uint32_t width;
    uint32_t height;
    uint32_t source_mip{};
    uint32_t source_layer{};
    uint32_t target_mip{};
    uint32_t target_layer{};
};

struct sampler_desc {
    sampler_filter filter{sampler_filter::point};
    sampler_address address_u{sampler_address::clamp};
    sampler_address address_v{sampler_address::clamp};
    sampler_address address_w{sampler_address::clamp};
    uint32_t max_anisotropy{};
    int32_t mip_lod_bias{};
};

struct shader_code {
    shader_stage stage;
    payload_kind kind;
    std::span<const std::byte> bytes;
    // The compiled entry is main for Slang SPIR-V and the bundle's source entry for MSL.
    std::string_view entry_point;
    // Precise SPIR-V must already declare its binary32 float-controls policy.
    bool precise_math{};
};

struct shader_binding {
    uint32_t set;
    uint32_t binding;
    resource_kind kind;
    shader_stage stages;
    uint32_t argument_index{};
    argument_space space{argument_space::buffer};
};

struct layout_element {
    resource_kind kind;
    shader_stage stages;
    bool dynamic_offset{};
};

struct graphics_set_binding {
    uint32_t slot;
    set_handle set;
    uint32_t dynamic_offset{};
};

struct resource_binding {
    token resource;
    uint32_t offset{};
    uint32_t range_bytes{};

    bool operator==(const resource_binding&) const = default;
};

struct vertex_stream {
    uint32_t stride;
    uint32_t instance_step{};

    bool operator==(const vertex_stream&) const = default;
};

struct vertex_attribute {
    uint32_t stream;
    uint32_t offset;
    vertex_format format;

    bool operator==(const vertex_attribute&) const = default;
};

using color = std::array<float, 4>;

struct color_attachment {
    pixel_format format;
    bool blend{};
    blend_factor source_color{blend_factor::one};
    blend_factor destination_color{blend_factor::zero};
    blend_operation color_operation{blend_operation::add};
    blend_factor source_alpha{blend_factor::one};
    blend_factor destination_alpha{blend_factor::zero};
    blend_operation alpha_operation{blend_operation::add};

    bool operator==(const color_attachment&) const = default;
};

struct depth_attachment {
    pixel_format format;
    bool test{};
    bool write{};
    compare comparison{compare::always};

    bool operator==(const depth_attachment&) const = default;
};

struct pipeline_desc {
    program_handle program{};
    std::span<const layout_handle> layouts{};
    std::span<const vertex_stream> streams{};
    std::span<const vertex_attribute> attributes{};
    std::span<const color_attachment> colors{};
    std::optional<depth_attachment> depth{};
    uint32_t sample_count{1};
    topology primitives{topology::triangle_list};
    cull_mode cull{cull_mode::none};
    fill_mode fill{fill_mode::solid};
    front_face winding{front_face::clockwise};
    bool depth_clip{true};
    color blend_constant{};
};

struct attachment_stores {
    uint64_t discard_colors{};
    bool discard_depth{};
    bool discard_stencil{};
};

struct rect {
    uint32_t x;
    uint32_t y;
    uint32_t width;
    uint32_t height;
};

} // namespace khaoz::render::gfx
