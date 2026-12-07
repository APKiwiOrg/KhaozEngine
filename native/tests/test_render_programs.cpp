#include "gpu_draw_shader_fixture.hpp"
#include "gpu_test_device.hpp"
#include "render/gfx/recorder.hpp"
#include "render/resource_registry.hpp"

#include <array>
#include <string>
#include <string_view>

namespace gfx = khaoz::render::gfx;
using khaoz::gpu::abi_u32;
using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;
using khaoz::render::resource_registry;

namespace {

struct render_fixture {
    headless host;
    khaoz_renderer_token renderer{};

    render_fixture() {
        const khaoz_render_renderer_desc desc{sizeof(desc), KHAOZ_RENDER_DESCRIPTOR_VERSION, host.id};
        ok(khaoz_render_renderer_create(&desc, &renderer, nullptr));
    }

    ~render_fixture() { khaoz_render_renderer_destroy(renderer, nullptr); }
};

struct program_fixture {
    std::string id{"fixture"};
    std::string variant{"variant"};
    khaoz_gpu_shader_payload vertex{sizeof(vertex),
                                    KHAOZ_GPU_DESCRIPTOR_VERSION,
                                    KHAOZ_GPU_SHADER_VERTEX,
                                    KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                    draw_shader_words.data(),
                                    "vert",
                                    sizeof(draw_shader_words),
                                    4,
                                    0};
    khaoz_gpu_shader_payload fragment{sizeof(fragment),
                                      KHAOZ_GPU_DESCRIPTOR_VERSION,
                                      KHAOZ_GPU_SHADER_FRAGMENT,
                                      KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,
                                      draw_shader_words.data(),
                                      "frag",
                                      sizeof(draw_shader_words),
                                      4,
                                      0};
    khaoz_gpu_shader_binding_v2 binding{sizeof(binding),
                                        KHAOZ_GPU_DESCRIPTOR_VERSION,
                                        0,
                                        0,
                                        KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                        KHAOZ_GPU_SHADER_FRAGMENT,
                                        0,
                                        KHAOZ_GPU_METAL_NAMESPACE_BUFFER};
    khaoz_render_program_record record{
        {id.data(), variant.data(), 7, 7}, &vertex, &fragment, nullptr, &binding, 1, 0, 0, 0};
};

khaoz_render_program_table table(std::span<const khaoz_render_program_record> records, uint32_t options = 0) {
    return {sizeof(khaoz_render_program_table),    KHAOZ_RENDER_DESCRIPTOR_VERSION, records.data(),
            static_cast<uint32_t>(records.size()), KHAOZ_GPU_SHADER_PAYLOAD_SPIRV,  options};
}

void check_key(const khaoz_render_program_refusal& refusal, const khaoz_render_program_key& key) {
    CHECK(refusal.program_key.id == key.id);
    CHECK(refusal.program_key.variant == key.variant);
    CHECK(refusal.program_key.id_bytes == key.id_bytes);
    CHECK(refusal.program_key.variant_bytes == key.variant_bytes);
}

} // namespace

TEST_SUITE("RenderPrograms") {
    TEST_CASE("MalformedProgramTablesRefuseWithTheRowAndLeaveEarlierRowsUnregistered") {
        const render_fixture host;
        program_fixture good;
        program_fixture bad;
        bad.record.key.variant = "bad";
        bad.record.key.variant_bytes = 3;
        const std::array duplicate_bindings{bad.binding, bad.binding};
        SUBCASE("missing id") { bad.record.key.id_bytes = 0; }
        SUBCASE("invalid UTF-8 variant") { bad.record.key.variant = "\xed\xa0\x80"; }
        SUBCASE("incomplete graphics stages") { bad.record.fragment = nullptr; }
        SUBCASE("graphics workgroup") { bad.record.workgroup_x = 1; }
        SUBCASE("incomplete compute workgroup") {
            bad.vertex.stage = KHAOZ_GPU_SHADER_COMPUTE;
            bad.record.compute = bad.record.vertex;
            bad.record.vertex = nullptr;
            bad.record.fragment = nullptr;
        }
        SUBCASE("wrong payload format") { bad.vertex.kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL; }
        SUBCASE("wrong shader stage") { bad.vertex.stage = KHAOZ_GPU_SHADER_FRAGMENT; }
        SUBCASE("unknown payload descriptor version") { ++bad.vertex.version; }
        SUBCASE("truncated SPIR-V word") { --bad.vertex.byte_count; }
        SUBCASE("missing entry name") { bad.vertex.entry_point = nullptr; }
        SUBCASE("invalid precision") { bad.vertex.precise_math = 2; }
        SUBCASE("missing binding rows") { bad.record.bindings = nullptr; }
        SUBCASE("invalid binding kind") { bad.binding.kind = 99; }
        SUBCASE("invalid binding stage") { bad.binding.stages = KHAOZ_GPU_SHADER_COMPUTE; }
        SUBCASE("invalid binding namespace") { bad.binding.metal_namespace = KHAOZ_GPU_METAL_NAMESPACE_SAMPLER; }
        SUBCASE("duplicate logical binding") {
            bad.record.bindings = duplicate_bindings.data();
            bad.record.binding_count = static_cast<uint32_t>(duplicate_bindings.size());
        }

        const std::array records{good.record, bad.record};
        const auto request = table(records);
        khaoz_render_program_refusal refusal{};
        CHECK(khaoz_render_programs_register(host.renderer, &request, nullptr, 0, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.render.reason == abi_u32(KHAOZ_RENDER_REASON_PROGRAM_MALFORMED));
        CHECK(refusal.render.renderer == host.renderer);
        CHECK(refusal.render.device == host.host.id);
        CHECK(refusal.program_index == 1);
        check_key(refusal, bad.record.key);
        khaoz_render_resource_token program{};
        CHECK(khaoz_render_program_resolve(host.renderer, &good.record.key, &program, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.render.reason == abi_u32(KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN));
    }

    TEST_CASE("DuplicateKeyRefusalIdentifiesTheRepeatedVariant") {
        const render_fixture host;
        const program_fixture fixture;
        khaoz_render_program_refusal refusal{};
        SUBCASE("within one table") {
            const std::array records{fixture.record, fixture.record};
            const auto request = table(records);
            CHECK(khaoz_render_programs_register(host.renderer, &request, nullptr, 0, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.program_index == 1);
        }
        SUBCASE("across tables") {
            const auto request = table(std::span{&fixture.record, 1});
            REQUIRE(khaoz_render_programs_register(host.renderer, &request, nullptr, 0, &refusal) == KHAOZ_OK);
            CHECK(khaoz_render_programs_register(host.renderer, &request, nullptr, 0, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.program_index == 0);
        }
        CHECK(refusal.render.reason == abi_u32(KHAOZ_RENDER_REASON_PROGRAM_DUPLICATE));
        check_key(refusal, fixture.record.key);
    }

    TEST_CASE("LazyLookupUsesOwnedCopiesAndKeepsVariantsDistinct") {
        const render_fixture host;
        {
            program_fixture first;
            program_fixture second;
            auto words = draw_shader_words;
            std::string entry{"vert"};
            first.vertex.bytes = words.data();
            first.vertex.entry_point = entry.data();
            second.record.key.variant = nullptr;
            second.record.key.variant_bytes = 0;
            const std::array records{first.record, second.record};
            const auto request = table(records);
            REQUIRE(khaoz_render_programs_register(host.renderer, &request, nullptr, 0, nullptr) == KHAOZ_OK);
            first.id[0] = 'X';
            first.variant[0] = 'X';
            words.fill(0);
            entry[0] = 'X';
            first.vertex = {};
        }
        const khaoz_render_program_key key{"fixture", "variant", 7, 7};
        const khaoz_render_program_key default_key{"fixture", nullptr, 7, 0};
        const khaoz_render_program_key unknown{"fixture", "unknown", 7, 7};
        khaoz_render_resource_token program{};
        khaoz_render_resource_token again{};
        REQUIRE(khaoz_render_program_resolve(host.renderer, &key, &program, nullptr) == KHAOZ_OK);
        CHECK(program != 0);
        ok(khaoz_render_program_resolve(host.renderer, &key, &again, nullptr));
        CHECK(program == again);
        ok(khaoz_render_program_resolve(host.renderer, &default_key, &again, nullptr));
        CHECK(again != 0);
        CHECK(program != again);
        khaoz_render_program_refusal refusal{};
        CHECK(khaoz_render_program_resolve(host.renderer, &unknown, &again, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(again == 0);
        CHECK(refusal.render.reason == abi_u32(KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN));
        CHECK(refusal.program_index == KHAOZ_RENDER_NO_PROGRAM_INDEX);
        check_key(refusal, unknown);
    }

    TEST_CASE("EagerRegistrationReportsFailureAndStillCreatesTheNextProgram") {
        const render_fixture host;
        const program_fixture good;
        program_fixture bad;
        bad.record.key.variant = "bad";
        bad.record.key.variant_bytes = 3;
        bad.vertex.entry_point = "missing";
        bad.vertex.entry_point_bytes = 7;
        const std::array records{bad.record, good.record};
        const auto request = table(records, KHAOZ_RENDER_PROGRAM_EAGER);
        std::array<khaoz_render_program_result, 2> results{};
        REQUIRE(khaoz_render_programs_register(host.renderer, &request, results.data(),
                                               static_cast<uint32_t>(results.size()), nullptr) == KHAOZ_OK);
        CHECK(results[0].program == 0);
        CHECK(results[0].refusal.render.reason == abi_u32(KHAOZ_RENDER_REASON_PROGRAM_CREATION));
        CHECK(results[0].refusal.gpu_refusal.reason != 0);
        CHECK(results[0].refusal.program_index == 0);
        check_key(results[0].refusal, bad.record.key);
        CHECK(results[1].program != 0);
        CHECK(results[1].refusal.render.reason == 0);
        khaoz_render_resource_token cached{};
        ok(khaoz_render_program_resolve(host.renderer, &good.record.key, &cached, nullptr));
        CHECK(cached == results[1].program);
    }
}

TEST_SUITE("RenderResources") {
    TEST_CASE("RetirementRevokesOnlyTheOwnerTokenAndReleasesAfterCompletion") {
        headless host;
        const gfx::device gpu{gfx::device_handle{host.id}};
        resource_registry registry{gpu};
        resource_registry other{gpu};
        const auto foreign = other.add(gpu.create_fence());
        const auto resource = registry.add(gpu.create_fence());
        const auto completion = registry.add(gpu.create_fence());
        const auto resource_gpu = registry.borrow<gfx::object_kind::fence>(resource);
        const auto completion_gpu = registry.borrow<gfx::object_kind::fence>(completion);
        CHECK(resource_gpu.id() != 0);
        CHECK(other.borrow<gfx::object_kind::fence>(resource).id() == 0);
        CHECK(registry.borrow<gfx::object_kind::fence>(foreign).id() == 0);
        CHECK(registry.borrow<gfx::object_kind::buffer>(resource).id() == 0);

        registry.retire(std::span{&resource, 1}, completion);
        registry.collect();
        CHECK(registry.borrow<gfx::object_kind::fence>(resource).id() == 0);
        CHECK_FALSE(gpu.fence_signaled(resource_gpu));
        const auto commands = gpu.create_commands();
        const gfx::recorder record{gpu.borrow(), commands.borrow()};
        record.begin();
        record.end();
        gpu.submit(commands.borrow(), completion_gpu);
        REQUIRE(gpu.drain());
        registry.collect();

        uint32_t signaled{};
        CHECK(khaoz_gpu_fence_signaled(host.id, resource_gpu.id(), &signaled, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_gpu_fence_signaled(host.id, completion_gpu.id(), &signaled, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
        const auto replacement = registry.add(gpu.create_fence());
        CHECK(replacement != completion);
        CHECK(registry.borrow<gfx::object_kind::fence>(resource).id() == 0);
        CHECK(registry.borrow<gfx::object_kind::fence>(completion).id() == 0);
    }

    TEST_CASE("DrainReleasesLiveResourcesWhileLeavingHostResourcesLive") {
        headless host;
        const gfx::device gpu{gfx::device_handle{host.id}};
        resource_registry registry{gpu};
        const auto token = registry.add(gpu.create_fence());
        const auto owned = registry.borrow<gfx::object_kind::fence>(token);
        const auto external = gpu.create_fence();
        const auto commands = gpu.create_commands();
        const gfx::recorder record{gpu.borrow(), commands.borrow()};
        record.begin();
        record.end();
        gpu.submit(commands.borrow(), external.borrow());

        REQUIRE(registry.drain());
        uint32_t signaled{};
        CHECK(khaoz_gpu_fence_signaled(host.id, owned.id(), &signaled, nullptr) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(gpu.fence_signaled(external.borrow()));
    }
}
