#include "water_ocean_pass.hpp"

#include "asset_failure.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::render {
namespace {

using enum gfx::texture_usage;

// The parameter block of both kernels, in its declared order.
struct ocean_parameters {
    std::array<frame_vec4, KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES> cascade;
    frame_vec4 timing;
    frame_vec4 foaming;
};

static_assert(sizeof(ocean_parameters) == 80);

std::string_view kernel_variant(uint32_t resolution) {
    constexpr std::array<std::string_view, 4> variants{"n32", "n64", "n128", "n256"};
    return variants.at(static_cast<std::size_t>(std::countr_zero(resolution / KHAOZ_ASSETS_WATER_SPECTRUM_MIN_SIDE)));
}

compute_pipeline kernel(renderer_state& renderer, std::string_view id, uint32_t resolution) {
    return {renderer.gpu, renderer.programs, renderer.resources, id, kernel_variant(resolution)};
}

uint32_t texel_count(const water_ocean_shape& shape) noexcept {
    return shape.resolution * shape.resolution * shape.cascades;
}

uint32_t work_bytes(const water_ocean_shape& shape) noexcept {
    constexpr uint32_t complex_fields = 4;
    return texel_count(shape) * complex_fields * 2 * static_cast<uint32_t>(sizeof(float));
}

uint32_t foam_bytes(const water_ocean_shape& shape) noexcept {
    return texel_count(shape) * static_cast<uint32_t>(sizeof(float));
}

// Every cascade's displacement, then every cascade's slope, foam and Jacobian.
gfx::texture_desc storage_image(const water_ocean_shape& shape) noexcept {
    return {.width = shape.resolution,
            .height = shape.resolution,
            .format = gfx::pixel_format::rgba16_float,
            .usage = storage | sampled,
            .array_layers = 2 * shape.cascades,
            .is_array = true};
}

gfx::texture_desc mipped_image(const water_ocean_shape& shape) noexcept {
    auto image = storage_image(shape);
    image.usage = sampled | generate_mipmaps;
    image.mip_levels = full_mip_levels(shape.resolution);
    return image;
}

float step_since(std::optional<float> last, float now) noexcept {
    // A pause or a jump would spike the foam, and a step back would run its decay backwards.
    constexpr float longest_step = 0.1F;
    const float step = last ? now - *last : 0.0F;
    // A step that is no number fails this comparison and counts as none.
    return step > 0.0F ? std::min(step, longest_step) : 0.0F;
}

ocean_parameters pack_parameters(const water_ocean_frame& ocean, float time, float step) noexcept {
    const auto& settings = ocean.settings;
    const auto& spectrum = ocean.spectrum;
    ocean_parameters block{
        .cascade = {},
        .timing = {time, step, settings.choppiness, settings.depth_metres},
        .foaming = {settings.foam_gain, settings.foam_bias, settings.foam_dissipation,
                    static_cast<float>(spectrum.cascades)},
    };
    for (std::size_t i = 0; i < block.cascade.size(); ++i)
        block.cascade[i][0] = spectrum.tile_metres[i < spectrum.cascades ? i : 0];
    return block;
}

} // namespace

water_ocean_state::water_ocean_state(renderer_state& renderer, const water_ocean_shape& shape)
    : shape_(shape), rows_(kernel(renderer, "ocean.row", shape.resolution)),
      columns_(kernel(renderer, "ocean.column", shape.resolution)),
      parameters_(renderer.gpu.create_buffer(sizeof(ocean_parameters), gfx::buffer_usage::uniform)),
      work_(renderer.gpu.create_buffer(work_bytes(shape), gfx::buffer_usage::structured_write)),
      foam_(renderer.gpu.create_buffer(foam_bytes(shape), gfx::buffer_usage::structured_write)),
      layers_(renderer.gpu.create_texture(storage_image(shape))),
      column_set_(renderer.gpu.create_set(columns_.layout(0),
                                          std::array{parameter_row(), work_row(),
                                                     gfx::resource_binding{foam_.borrow().id(), 0, foam_bytes(shape)},
                                                     gfx::resource_binding{layers_.borrow().id()}})) {
    if (shape_.mipped)
        levels_ = renderer.gpu.create_texture(mipped_image(shape_));
}

gfx::resource_binding water_ocean_state::parameter_row() const noexcept {
    return {parameters_.borrow().id(), 0, sizeof(ocean_parameters)};
}

gfx::resource_binding water_ocean_state::work_row() const noexcept {
    return {work_.borrow().id(), 0, work_bytes(shape_)};
}

recorded_buffer water_ocean_state::foam() const noexcept { return {foam_.borrow(), foam_bytes(shape_)}; }

recorded_lut water_ocean_state::map() const noexcept {
    if (shape_.mipped)
        return {levels_.borrow(), mipped_image(shape_)};
    return {layers_.borrow(), storage_image(shape_)};
}

gfx::owned_handle<gfx::object_kind::resource_set> water_ocean_state::bind_spectrum(gfx::device gpu,
                                                                                   gfx::buffer_handle spectrum) const {
    const gfx::resource_binding amplitudes{spectrum.id(), 0,
                                           texel_count(shape_) * static_cast<uint32_t>(sizeof(frame_vec4))};
    return gpu.create_set(rows_.layout(0), std::array{parameter_row(), amplitudes, work_row()});
}

void water_ocean_state::clear_foam(const gfx::recorder& commands) const {
    upload(commands, foam_.borrow(), std::vector<float>(texel_count(shape_)));
}

void water_ocean_state::evolve(const gfx::recorder& commands, gfx::set_handle spectrum_rows,
                               std::span<const std::byte> block) const {
    commands.update_buffer(parameters_.borrow(), 0, block);
    const auto dispatch = [&](const compute_pipeline& kernel, gfx::set_handle set) {
        commands.set_compute_pipeline(kernel.pipeline());
        commands.set_compute_set(0, set);
        commands.dispatch(shape_.resolution, shape_.cascades, 1);
    };
    dispatch(rows_, spectrum_rows);
    dispatch(columns_, column_set_.borrow());
    if (!shape_.mipped)
        return;
    for (uint32_t layer = 0; layer < 2 * shape_.cascades; ++layer) {
        const gfx::texture_copy base_level{
            .width = shape_.resolution, .height = shape_.resolution, .source_layer = layer, .target_layer = layer};
        commands.copy_texture(layers_.borrow(), levels_.borrow(), &base_level);
    }
    commands.generate_mipmaps(levels_.borrow());
}

void water_ocean_state::abandon() noexcept {
    column_set_.abandon();
    levels_.abandon();
    layers_.abandon();
    foam_.abandon();
    work_.abandon();
    parameters_.abandon();
    columns_.abandon();
    rows_.abandon();
}

pass_access water_ocean_pass::access(const pass_context& context) const {
    return {.active = context.frame.images.water.ocean.wanted};
}

void water_ocean_pass::prepare(pass_context& context) {
    const auto& ocean = context.frame.images.water.ocean;
    const water_ocean_shape shape{ocean.spectrum.resolution, ocean.spectrum.cascades, ocean.mipped};
    const auto spectrum = context.renderer.assets.water_fields().find_spectrum(ocean.settings.spectrum_key);
    // The slots of the frame describe the spectrum its preparation found.
    if (!spectrum || spectrum->facts.resolution != shape.resolution || spectrum->facts.cascades != shape.cascades)
        throw asset_failure{KHAOZ_ERROR_STALE_HANDLE, KHAOZ_ASSETS_REASON_STALE,
                            "The ocean of the frame names a spectrum that is not live"};
    if (!live_ || live_->shape() != shape)
        pending_ = std::make_unique<water_ocean_state>(context.renderer, shape);
    if (pending_ || live_spectrum_->spectrum != spectrum->token)
        pending_spectrum_ = std::make_unique<spectrum_binding>(
            spectrum->token, state().bind_spectrum(context.renderer.gpu, spectrum->amplitudes));
    time_ = context.frame.view.effect_time_seconds;
}

void water_ocean_pass::record(pass_context& context) {
    const auto& commands = context.commands;
    if (pending_)
        pending_->clear_foam(commands);
    const auto block = pack_parameters(context.frame.images.water.ocean, time_, step_since(last_time_, time_));
    const auto bytes = std::as_bytes(std::span{&block, 1});
    context.diagnostics.keep_upload(KHAOZ_RENDER_DIAGNOSTIC_OCEAN_PARAMETERS, bytes);
    state().evolve(commands, (pending_spectrum_ ? pending_spectrum_ : live_spectrum_)->set.borrow(), bytes);
    ++context.result.recorded_pass_count;
}

void water_ocean_pass::publish() noexcept {
    if (pending_)
        live_ = std::move(pending_);
    if (pending_spectrum_)
        live_spectrum_ = std::move(pending_spectrum_);
    last_time_ = time_;
}

void water_ocean_pass::discard() noexcept {
    pending_spectrum_.reset();
    pending_.reset();
}

void water_ocean_pass::abandon() noexcept {
    for (auto* spectrum : {live_spectrum_.get(), pending_spectrum_.get()})
        if (spectrum != nullptr)
            spectrum->set.abandon();
    for (auto* state : {live_.get(), pending_.get()})
        if (state != nullptr)
            state->abandon();
}

} // namespace khaoz::render
