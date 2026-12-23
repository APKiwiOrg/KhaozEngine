#include "doctest/doctest.h"
#include "render/gfx/readback.hpp"
#include "render/rigid_resources.hpp"
#include "render_assets_fixture.hpp"
#include "render_dispatch_fixture.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint32_t caustic_map_slot = 16;
constexpr uint32_t caustic_sampler_slot = 17;
constexpr gfx::texture_desc reader_target{4, 2, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::render_target};

class reordered_reader final : public recording_pass {
  public:
    explicit reordered_reader(gfx::framebuffer_handle target)
        : recording_pass(recording_slot::opaque), target_(target) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override {
        constexpr std::array colors{gfx::color_attachment{reader_target.format}};
        pipeline_ = &context.pipeline({"show", {}}, {.colors = colors});
    }
    void bind_shared_rows(pass_context& context) override {
        const auto& rows = context.renderer.rigid.bindings();
        set_ =
            context.targets.resource_set("fixture.reordered", pipeline_->layout(0),
                                         std::array{rows.shared(caustic_map_slot), rows.shared(caustic_sampler_slot)});
    }
    void record(pass_context& context) override {
        context.commands.set_framebuffer(target_);
        pipeline_->bind(context.commands, std::array{gfx::graphics_set_binding{0, set_}});
        context.commands.draw(3);
    }
    void abandon() noexcept override {}

  private:
    gfx::framebuffer_handle target_;
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

class rigid_reader final : public recording_pass {
  public:
    rigid_reader(gfx::framebuffer_handle target, resource_token mesh)
        : recording_pass(recording_slot::opaque), target_(target), mesh_(mesh) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override {
        constexpr std::array colors{gfx::color_attachment{reader_target.format}};
        auto& renderer = context.renderer;
        pipeline_ =
            &context.pipeline({"model.rigid", {}}, {.colors = colors}, renderer.rigid.layout(renderer.programs));
    }
    void record(pass_context& context) override {
        context.commands.set_framebuffer(target_);
        const auto set = present(context.renderer.assets.mesh(mesh_)).material_set;
        pipeline_->bind(context.commands, std::array{gfx::graphics_set_binding{0, set}});
        context.commands.draw(3);
    }
    void abandon() noexcept override {}

  private:
    gfx::framebuffer_handle target_;
    resource_token mesh_;
    const frame_pipeline* pipeline_{};
};

// The show program with its image and sampler moved to the caustic rows of model.rigid.
auto caustic_shader_words() {
    struct row {
        uint32_t variable;
        uint32_t from;
        uint32_t to;
    };
    auto words = dispatch_shader_words;
    for (const auto& moved : {row{14, 0, caustic_map_slot}, row{15, 1, caustic_sampler_slot}}) {
        const std::array binding{0x00040047u, moved.variable, 0x21u, moved.from};
        const auto decoration = std::ranges::search(words, binding);
        REQUIRE(!decoration.empty());
        decoration.begin()[3] = moved.to;
    }
    return words;
}

void register_caustic_rigid(program_table& programs) {
    constexpr std::string_view id = "model.rigid";
    const auto reflection = rigid_reflection();
    const auto words = caustic_shader_words();
    program_fixture program;
    program.fragment.bytes = words.data();
    program.fragment.byte_count = sizeof(words);
    program.fragment.entry_point = "show";
    program.record.key = {id.data(), nullptr, static_cast<uint32_t>(id.size()), 0};
    program.record.bindings = reflection.data();
    program.record.binding_count = static_cast<uint32_t>(reflection.size());
    const auto rows = table(std::span{&program.record, 1});
    khaoz_render_program_refusal refusal{};
    ok(programs.register_programs(&rows, nullptr, 0, refusal));
}

class late_water_row final : public recording_pass {
  public:
    explicit late_water_row(const gfx::texture_handle& map) : recording_pass(recording_slot::after_opaque), map_(map) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override {
        context.renderer.rigid.bindings().publish(rigid_binding_owner::water, caustic_map_slot, {map_.id()});
    }
    void record(pass_context&) override {}
    void abandon() noexcept override {}

  private:
    const gfx::texture_handle& map_;
};

TEST_SUITE("RenderRigidBindingTable") {
    TEST_CASE("EveryRigidSetZeroBindingHasOneOwner") {
        std::array<unsigned, rigid_resources::binding_count> owners{};
        for (const auto& binding : rigid_binding_owners) {
            REQUIRE(binding.slot < owners.size());
            ++owners[binding.slot];
        }
        for (const auto count : owners)
            CHECK(count == 1);
    }

    TEST_CASE("OnlyTheOwnerCanPublishASetZeroBinding") {
        rigid_binding_table table;
        constexpr uint32_t frame_slot = 0;
        constexpr gfx::resource_binding original{1, 0, rigid_resources::frame_uniform_bytes};
        table.publish(rigid_binding_owner::frame, frame_slot, original);
        const auto generation = table.generation();
        CHECK_THROWS_AS(table.publish(rigid_binding_owner::atmosphere, frame_slot, {2}), std::logic_error);
        CHECK(table.generation() == generation);
        CHECK(table.for_material({}, {}).at(frame_slot) == original);
        CHECK(table.shared(frame_slot) == original);
    }

    TEST_CASE("AReplacedRowRetiresItsResourceUnlessARowOrTheRendererStillHoldsIt") {
        using enum rigid_binding_owner;
        rigid_binding_table table;
        CHECK(table.retired_since({}).empty());
        table.publish(point_shadows, 9, {1});
        table.publish(point_shadows, 10, {2});
        table.keep_rows();
        const auto initial = table;

        table.publish(cascade, 7, {3});
        table.publish(point_shadows, 9, {4});
        CHECK(table.retired_since(initial).empty());
        const auto recorded = table;
        CHECK(table.retired_since(recorded).empty());

        table.publish(point_shadows, 10, {4});
        table.publish(point_shadows, 9, {1});
        CHECK(table.retired_since(recorded).empty());
        table.publish(cascade, 7, {5});
        table.publish(cascade, 7, {6});
        CHECK(table.retired_since(recorded) == std::vector<uint64_t>{3});
    }
}

TEST_SUITE("RenderMaterialGenerations") {
    TEST_CASE("AWaterRowPublishedLastReachesTheRigidSetsAndASetInAnotherOrder") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& renderer = resolve(scene.renderer);
            register_caustic_rigid(renderer.programs);
            register_dispatch_programs(renderer.programs, gfx::payload_kind::spirv);
            const auto& gpu = renderer.gpu;
            const auto white = material_request();
            const auto mesh = renderer.assets.create_mesh(mesh_request(renderer.assets.create_material(white)));

            constexpr size_t texels = size_t{reader_target.width} * reader_target.height;
            const auto solid = [&](std::array<uint8_t, 4> color) {
                std::array<std::array<uint8_t, 4>, texels> pixels{};
                pixels.fill(color);
                auto map = gpu.create_texture({.width = reader_target.width,
                                               .height = reader_target.height,
                                               .format = reader_target.format,
                                               .usage = gfx::texture_usage::sampled,
                                               .is_array = true});
                gpu.upload_texture(map.borrow(), {reader_target.width, reader_target.height},
                                   std::as_bytes(std::span{pixels}));
                return map;
            };
            constexpr std::array<uint8_t, 4> red{255, 0, 0, 255};
            constexpr std::array<uint8_t, 4> green{0, 255, 0, 255};
            const auto first = solid(red);
            const auto grown = solid(green);
            const std::array images{gpu.create_texture(reader_target), gpu.create_texture(reader_target)};
            const auto reordered_target = gpu.create_framebuffer(std::array{images[0].borrow()});
            const auto rigid_target = gpu.create_framebuffer(std::array{images[1].borrow()});

            auto published = first.borrow();
            pass_list passes;
            passes.push_back(std::make_unique<reordered_reader>(reordered_target.borrow()));
            passes.push_back(std::make_unique<rigid_reader>(rigid_target.borrow(), mesh));
            passes.push_back(std::make_unique<late_water_row>(published));
            const khaoz_render_renderer_desc description{sizeof(description),
                                                         KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                                         device.id,
                                                         KHAOZ_GPU_BACKEND_VULKAN,
                                                         1,
                                                         {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                                         KHAOZ_RENDER_NO_DEPTH,
                                                         1};
            frame_recording recording{description, std::move(passes), {}};
            const auto list = gpu.create_commands();
            const gfx::recorder commands{gpu.borrow(), list.borrow()};
            const auto check_drawn = [&](const std::array<uint8_t, 4>& color) {
                prepared_frame frame;
                frame.view.internal_width = 4;
                frame.view.internal_height = 4;
                commands.begin();
                recording.record(renderer, frame, list.borrow(), {});
                commands.end();
                gpu.submit(list.borrow());
                REQUIRE(gpu.drain());
                for (size_t reader = 0; reader < images.size(); ++reader) {
                    CAPTURE(reader);
                    const auto pixels = gfx::read_rgba(gpu, images.at(reader).borrow(), reader_target);
                    REQUIRE(pixels.size() == texels * 4);
                    CHECK(std::ranges::equal(std::span{pixels}.first<4>(), color));
                }
            };

            check_drawn(red);
            const auto rigid_set = present(renderer.assets.mesh(mesh)).material_set.id();
            check_drawn(red);
            CHECK(present(renderer.assets.mesh(mesh)).material_set.id() == rigid_set);

            published = grown.borrow();
            check_drawn(green);
            CHECK(present(renderer.assets.mesh(mesh)).material_set.id() != rigid_set);
        }
        device.verify_and_close();
    }
}
} // namespace
