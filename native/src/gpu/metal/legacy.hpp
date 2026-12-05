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

} // namespace khaoz::metal::legacy
