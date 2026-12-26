#include "interior_cut_pass.hpp"

#include "renderer_state.hpp"

#include <array>

namespace khaoz::render {

void interior_cut_pass::prepare(pass_context& context) {
    auto& rigid = context.renderer.rigid;
    auto texels = context.renderer.assets.interior_fields().texels(context.frame.images.interior.field);
    if (texels.id() == 0)
        texels = rigid.placeholder(row);
    auto& rows = rigid.bindings();
    const auto recorded = rows.shared(row);
    if (recorded.resource == texels.id())
        return;
    rows_ = &rows;
    recorded_row_ = recorded;
    rows.publish(rigid_binding_owner::interior_cut, row, {texels.id()});
    ++version_;
}

void interior_cut_pass::discard() noexcept {
    if (rows_ == nullptr)
        return;
    rows_->publish(rigid_binding_owner::interior_cut, row, recorded_row_);
    rows_ = nullptr;
    --version_;
}

gfx::set_handle interior_cut_set(pass_context& context, std::string_view name, gfx::layout_handle layout) {
    auto& rigid = context.renderer.rigid;
    return context.targets.resource_set(
        name, layout,
        std::array{rigid.bindings().shared(interior_cut_pass::row), gfx::resource_binding{rigid.point_sampler().id()}});
}

} // namespace khaoz::render
