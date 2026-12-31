#include "canvas_state.hpp"

#include "abi/abi_guard.hpp"
#include "render/gfx/error.hpp"

#include <cstdlib>
#include <map>
#include <memory>
#include <mutex>

namespace {

using namespace khaoz::render;
using canvas::input_failure;

class registry {
  public:
    ~registry() {
        for (auto& entry : entries_)
            entry.second->abandon();
    }

    khaoz_canvas_token add(std::shared_ptr<canvas::state> value) {
        const std::lock_guard lock(mutex_);
        const auto token = next_;
        entries_.emplace(token, std::move(value));
        ++next_;
        return token;
    }

    std::shared_ptr<canvas::state> get(khaoz_canvas_token token) {
        const std::lock_guard lock(mutex_);
        const auto entry = entries_.find(token);
        if (entry == entries_.end())
            throw input_failure{KHAOZ_CANVAS_REASON_TOKEN};
        if (!entry->second->owned_by_caller())
            throw input_failure{KHAOZ_CANVAS_REASON_THREAD};
        return entry->second;
    }

    void erase(khaoz_canvas_token token) {
        const std::lock_guard lock(mutex_);
        entries_.erase(token);
    }

  private:
    std::mutex mutex_;
    khaoz_canvas_token next_{1};
    std::map<khaoz_canvas_token, std::shared_ptr<canvas::state>> entries_;
};

registry& canvases() {
    static registry value;
    return value;
}

template <class Body> khaoz_status call(khaoz_canvas_token token, khaoz_canvas_refusal* refusal, const Body& body) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        khaoz_canvas_refusal details{};
        details.row = KHAOZ_CANVAS_NO_ROW;
        details.canvas = token;
        if (refusal)
            *refusal = details;
        khaoz_status status = KHAOZ_OK;
        try {
            body();
        } catch (const input_failure& error) {
            details.reason = error.reason;
            details.row = error.row;
            khaoz::abi::set_last_error(error.what());
            status = KHAOZ_ERROR_INVALID_ARGUMENT;
        } catch (const gfx::error& error) {
            details.reason = KHAOZ_CANVAS_REASON_GPU;
            details.gpu = error.refusal;
            status = error.status;
        } catch (const std::bad_alloc&) {
            details.reason = KHAOZ_CANVAS_REASON_ALLOCATION;
            khaoz::abi::set_last_error("Could not allocate canvas storage");
            status = KHAOZ_ERROR_OUT_OF_MEMORY;
        }
        if (refusal && status != KHAOZ_OK)
            *refusal = details;
        return status;
    });
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_canvas_create(const khaoz_canvas_desc* desc, khaoz_canvas_token* canvas,
                                            khaoz_canvas_refusal* refusal) {
    if (canvas)
        *canvas = 0;
    return call(0, refusal, [&] {
        if (!canvas || !desc || desc->size != sizeof(*desc) || desc->version != KHAOZ_CANVAS_DESCRIPTOR_VERSION ||
            (desc->backend != KHAOZ_GPU_BACKEND_METAL && desc->backend != KHAOZ_GPU_BACKEND_VULKAN))
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        const auto payload =
            desc->backend == KHAOZ_GPU_BACKEND_METAL ? gfx::payload_kind::msl : gfx::payload_kind::spirv;
        *canvas = canvases().add(
            std::make_shared<khaoz::render::canvas::state>(gfx::device{gfx::device_handle{desc->device}}, payload));
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_register_programs(khaoz_canvas_token canvas,
                                                       const khaoz_render_program_table* table,
                                                       khaoz_render_program_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        khaoz_render_program_refusal details{};
        details.program_index = KHAOZ_RENDER_NO_PROGRAM_INDEX;
        khaoz_status status = KHAOZ_OK;
        try {
            status = canvases().get(canvas)->programs.register_programs(table, nullptr, 0, details);
        } catch (const input_failure& error) {
            details.render.reason = error.reason == KHAOZ_CANVAS_REASON_THREAD ? KHAOZ_RENDER_REASON_WRONG_THREAD
                                                                               : KHAOZ_RENDER_REASON_RENDERER_STALE;
            status = KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (refusal)
            *refusal = details;
        return status;
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_record(khaoz_canvas_token canvas, const khaoz_canvas_record_desc* desc,
                                            khaoz_canvas_result* result, khaoz_canvas_refusal* refusal) {
    return call(canvas, refusal, [&] {
        const auto owner = canvases().get(canvas);
        if (!desc || !result || desc->size != sizeof(*desc) || desc->version != KHAOZ_CANVAS_DESCRIPTOR_VERSION)
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        *result = {};
        if (!desc->width || !desc->height || desc->width > 65536 || desc->height > 65536)
            throw input_failure{KHAOZ_CANVAS_REASON_TARGET};
        if (desc->row_count > KHAOZ_CANVAS_MAX_ROWS || (desc->row_count != 0 && !desc->rows))
            throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
        if (desc->fill_count > KHAOZ_CANVAS_MAX_ROWS || (desc->fill_count != 0 && !desc->fills) ||
            desc->picture_count > KHAOZ_CANVAS_MAX_ROWS || (desc->picture_count != 0 && !desc->pictures))
            throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
        if (desc->text_count > KHAOZ_CANVAS_MAX_ROWS || (desc->text_count != 0 && !desc->texts) ||
            desc->unit_count > KHAOZ_TEXT_MAX_UNITS || (desc->unit_count != 0 && !desc->units))
            throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
        const auto* reference = std::getenv("KHAOZ_CANVAS_PROBE_WHOLE");
        auto mode = canvas::quad_mode::normal;
        if (reference)
            mode = *reference == '1' ? canvas::quad_mode::whole
                                     : (*reference == '2' ? canvas::quad_mode::reference : canvas::quad_mode::normal);
        owner->record(*desc, *result, mode);
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_destroy(khaoz_canvas_token canvas, khaoz_canvas_refusal* refusal) {
    return call(canvas, refusal, [&] {
        const auto owner = canvases().get(canvas);
        if (!owner->resources.drain())
            throw input_failure{KHAOZ_CANVAS_REASON_GPU};
        canvases().erase(canvas);
    });
}
