#pragma once

#include "gpu/legacy_vulkan.hpp"

namespace khaoz::metal::legacy {

decltype(vulkan::legacy::buffer_create) buffer_create;
decltype(vulkan::legacy::buffer_update) buffer_update;
decltype(vulkan::legacy::buffer_map) buffer_map;
decltype(vulkan::legacy::buffer_unmap) buffer_unmap;
decltype(vulkan::legacy::buffer_try_read) buffer_try_read;
decltype(vulkan::legacy::resource_destroy) resource_destroy;
decltype(vulkan::legacy::device_wait) device_wait;
decltype(vulkan::legacy::device_drain_for_close) device_drain_for_close;
decltype(vulkan::legacy::commands_create) commands_create;
decltype(vulkan::legacy::commands_begin) commands_begin;
decltype(vulkan::legacy::commands_end) commands_end;
decltype(vulkan::legacy::commands_require_recording) commands_require_recording;
decltype(vulkan::legacy::commands_update_buffer) commands_update_buffer;
decltype(vulkan::legacy::commands_copy_buffer) commands_copy_buffer;
decltype(vulkan::legacy::submit) submit;
decltype(vulkan::legacy::fence_create) fence_create;
decltype(vulkan::legacy::fence_signaled) fence_signaled;
decltype(vulkan::legacy::fence_reset) fence_reset;

decltype(vulkan::legacy::graphics_pipeline_create) graphics_pipeline_create;
decltype(vulkan::legacy::graphics_pipeline_create_v2) graphics_pipeline_create_v2;
decltype(vulkan::legacy::commands_set_pipeline) commands_set_pipeline;
decltype(vulkan::legacy::commands_set_graphics_resource_set) commands_set_graphics_resource_set;
decltype(vulkan::legacy::commands_set_scissor) commands_set_scissor;
decltype(vulkan::legacy::commands_set_full_scissor) commands_set_full_scissor;
decltype(vulkan::legacy::commands_draw) commands_draw;
decltype(vulkan::legacy::framebuffer_create) framebuffer_create;
decltype(vulkan::legacy::commands_set_framebuffer) commands_set_framebuffer;
decltype(vulkan::legacy::commands_clear_color) commands_clear_color;
decltype(vulkan::legacy::commands_clear_depth) commands_clear_depth;
decltype(vulkan::legacy::commands_set_vertex_buffer) commands_set_vertex_buffer;
decltype(vulkan::legacy::commands_set_index_buffer) commands_set_index_buffer;
decltype(vulkan::legacy::commands_draw_indexed) commands_draw_indexed;
decltype(vulkan::legacy::resource_layout_create) resource_layout_create;
decltype(vulkan::legacy::resource_set_create) resource_set_create;
decltype(vulkan::legacy::sampler_create) sampler_create;
decltype(vulkan::legacy::texture_create) texture_create;
decltype(vulkan::legacy::texture_update) texture_update;
decltype(vulkan::legacy::commands_copy_texture) commands_copy_texture;
decltype(vulkan::legacy::commands_copy_swapchain_color) commands_copy_swapchain_color;
decltype(vulkan::legacy::texture_try_map) texture_try_map;
decltype(vulkan::legacy::texture_unmap) texture_unmap;
decltype(vulkan::legacy::commands_generate_mipmaps) commands_generate_mipmaps;

} // namespace khaoz::metal::legacy
