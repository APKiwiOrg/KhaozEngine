#include "compute_pipeline.hpp"

namespace khaoz::render {

compute_pipeline::compute_pipeline(gfx::device gpu, program_table& programs, const resource_registry& resources,
                                   std::string_view id, std::string_view variant) {
    const auto token = program_token(programs, id, variant);
    const auto bindings = programs.compute_bindings(id, variant);
    if (!bindings)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    layouts_ = program_layouts{gpu, *bindings};
    pipeline_ =
        gpu.create_compute_pipeline(resources.borrow<gfx::object_kind::compute_program>(token), layouts_.handles());
}

void compute_pipeline::abandon() noexcept {
    pipeline_.abandon();
    layouts_.abandon();
}

} // namespace khaoz::render
