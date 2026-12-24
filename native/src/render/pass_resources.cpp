#include "pass_resources.hpp"

#include <algorithm>
#include <stdexcept>
#include <utility>

namespace khaoz::render {
namespace {

constexpr auto image_name = [](const auto& image) -> std::string_view { return image->name; };
constexpr auto binds = [](const auto& set, uint64_t resource) {
    return std::ranges::find(set.bindings, resource, &gfx::resource_binding::resource) != set.bindings.end();
};

} // namespace

bool pass_resources::holds(std::string_view name) const noexcept {
    return std::ranges::find(images_, name, image_name) != images_.end();
}

void pass_resources::append_images(std::vector<uint64_t>& ids) const {
    for (const auto& entry : images_)
        ids.push_back(entry->texture.borrow().id());
}

gfx::texture_handle pass_resources::image(std::string_view name) const {
    const auto entry = std::ranges::find(images_, name, image_name);
    if (entry == images_.end())
        throw std::out_of_range("The pass has not prepared this target");
    return (*entry)->texture.borrow();
}

gfx::texture_handle pass_resources::ensure_image(std::string_view name, const gfx::texture_desc& description) {
    const auto entry = std::ranges::find(images_, name, image_name);
    if (entry != images_.end() && (*entry)->description == description)
        return (*entry)->texture.borrow();
    auto created =
        std::make_shared<named_image>(named_image{std::string{name}, description, gpu_.create_texture(description)});
    release_image(name);
    return images_.emplace_back(std::move(created))->texture.borrow();
}

void pass_resources::release_image(std::string_view name) {
    const auto entry = std::ranges::find(images_, name, image_name);
    if (entry == images_.end())
        return;
    const auto image = (*entry)->texture.borrow().id();
    std::erase_if(sets_, [image](const auto& set) { return binds(*set, image); });
    std::erase_if(framebuffers_, [image](const auto& framebuffer) {
        return framebuffer->depth.id() == image ||
               std::ranges::find(framebuffer->colors, image, &gfx::texture_handle::id) != framebuffer->colors.end();
    });
    images_.erase(entry);
}

void pass_resources::release_sets(std::string_view name) {
    std::erase_if(sets_, [name](const auto& set) { return set->name == name; });
}

void pass_resources::release_sets_without(std::string_view name, uint64_t resource) {
    std::erase_if(sets_, [=](const auto& set) { return set->name == name && !binds(*set, resource); });
}

void pass_resources::release_sets_except(std::string_view name, std::span<const gfx::resource_binding> bindings) {
    std::erase_if(sets_,
                  [=](const auto& set) { return set->name == name && !std::ranges::equal(set->bindings, bindings); });
}

void pass_resources::release_sets_naming(std::span<const uint64_t> resources) {
    std::erase_if(sets_, [resources](const auto& set) {
        return std::ranges::any_of(resources, [&set](uint64_t resource) { return binds(*set, resource); });
    });
}

gfx::framebuffer_handle pass_resources::framebuffer(std::span<const gfx::texture_handle> colors,
                                                    gfx::texture_handle depth) {
    const auto entry = std::ranges::find_if(framebuffers_, [&](const auto& candidate) {
        return candidate->depth.id() == depth.id() &&
               std::ranges::equal(candidate->colors, colors, {}, &gfx::texture_handle::id, &gfx::texture_handle::id);
    });
    if (entry != framebuffers_.end())
        return (*entry)->framebuffer.borrow();
    auto created = std::make_shared<framebuffer_entry>(
        framebuffer_entry{{colors.begin(), colors.end()}, depth, gpu_.create_framebuffer(colors, depth)});
    return framebuffers_.emplace_back(std::move(created))->framebuffer.borrow();
}

gfx::set_handle pass_resources::resource_set(std::string_view name, gfx::layout_handle layout,
                                             std::span<const gfx::resource_binding> bindings, uint32_t slot) {
    const auto entry = std::ranges::find_if(sets_, [&](const auto& candidate) {
        return candidate->name == name && candidate->slot == slot && candidate->layout.id() == layout.id();
    });
    if (entry != sets_.end() && std::ranges::equal((*entry)->bindings, bindings))
        return (*entry)->resource.borrow();
    // An entry another copy still holds is replaced here and never changed in place.
    auto created = std::make_shared<set_entry>(set_entry{
        std::string{name}, slot, layout, {bindings.begin(), bindings.end()}, gpu_.create_set(layout, bindings)});
    if (entry == sets_.end())
        return sets_.emplace_back(std::move(created))->resource.borrow();
    *entry = std::move(created);
    return (*entry)->resource.borrow();
}

void pass_resources::abandon() noexcept {
    for (const auto& entry : sets_)
        entry->resource.abandon();
    for (const auto& entry : framebuffers_)
        entry->framebuffer.abandon();
    for (const auto& entry : images_)
        entry->texture.abandon();
}

} // namespace khaoz::render
