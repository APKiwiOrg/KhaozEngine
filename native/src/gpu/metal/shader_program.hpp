#pragma once

#include "gpu/backend_device.hpp"

#include <Metal/Metal.hpp>
#include <map>

namespace khaoz::metal {

struct compiled_stage {
    NS::SharedPtr<MTL::Library> library;
    NS::SharedPtr<MTL::Function> function;
};

struct shader_program {
    std::array<std::shared_ptr<const compiled_stage>, 2> stages;
    std::vector<khaoz_gpu_shader_binding_v2> bindings;
    gpu::dispatch_groups workgroup;
};

class shader_cache {
  public:
    std::shared_ptr<shader_program> load(MTL::Device& adapter, const gpu::shader_program_request& request);
    void reset() noexcept { stages_.clear(); }

  private:
    struct stage_key {
        std::string source;
        std::string entry;
        uint32_t stage;
        MTL::LanguageVersion language;
        bool fast_math;
        bool preserve_invariance;
        auto operator<=>(const stage_key&) const = default;
    };

    static stage_key key_for(const khaoz_gpu_shader_payload& payload);
    static std::shared_ptr<const compiled_stage> compile(MTL::Device& adapter, const stage_key& key);
    std::shared_ptr<const compiled_stage> lookup(const stage_key& key);

    std::mutex gate_;
    std::map<stage_key, std::shared_ptr<const compiled_stage>> stages_;
};

} // namespace khaoz::metal
