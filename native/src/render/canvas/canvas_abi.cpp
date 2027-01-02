#include "canvas_rows.hpp"
#include "canvas_state.hpp"

#include "abi/abi_guard.hpp"
#include "render/gfx/error.hpp"

#include <map>
#include <memory>
#include <mutex>

namespace {

using namespace khaoz::render;
using canvas::input_failure;

template <class Value> class registry {
  public:
    explicit registry(khaoz_canvas_reason unknown) noexcept : unknown_(unknown) {}
    registry(const registry&) = delete;
    registry& operator=(const registry&) = delete;
    ~registry() {
        for (auto& entry : entries_)
            entry.second->abandon();
    }

    uint64_t add(std::shared_ptr<Value> value) {
        const std::lock_guard lock(mutex_);
        const auto token = next_;
        entries_.emplace(token, std::move(value));
        ++next_;
        return token;
    }

    std::shared_ptr<Value> get(uint64_t token) {
        const std::lock_guard lock(mutex_);
        const auto entry = entries_.find(token);
        if (entry == entries_.end())
            throw input_failure{unknown_};
        if (!entry->second->owned_by_caller())
            throw input_failure{KHAOZ_CANVAS_REASON_THREAD};
        return entry->second;
    }

    void erase(uint64_t token) {
        const std::lock_guard lock(mutex_);
        entries_.erase(token);
    }

  private:
    std::mutex mutex_;
    khaoz_canvas_reason unknown_;
    uint64_t next_{1};
    std::map<uint64_t, std::shared_ptr<Value>> entries_;
};

registry<canvas::state>& canvases() {
    static registry<canvas::state> value{KHAOZ_CANVAS_REASON_TOKEN};
    return value;
}

registry<canvas::row_list>& lists() {
    static registry<canvas::row_list> value{KHAOZ_CANVAS_REASON_LIST};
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
        if (!desc || !result || desc->size != sizeof(*desc) || desc->version != KHAOZ_CANVAS_RECORD_VERSION ||
            desc->exact > 1 || desc->reserved != 0)
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        *result = {};
        if (!desc->width || !desc->height || desc->width > 65536 || desc->height > 65536)
            throw input_failure{KHAOZ_CANVAS_REASON_TARGET};
        const auto list = lists().get(desc->list);
        owner->record(*desc, list->read(), *result,
                      desc->exact == 1 ? canvas::quad_mode::whole : canvas::quad_mode::normal);
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_list_create(khaoz_canvas_list_token* list, khaoz_canvas_list** arrays,
                                                 khaoz_canvas_refusal* refusal) {
    if (list)
        *list = 0;
    if (arrays)
        *arrays = nullptr;
    return call(0, refusal, [&] {
        if (!list || !arrays)
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        auto value = std::make_shared<canvas::row_list>();
        auto* const shown = value->arrays();
        *list = lists().add(std::move(value));
        *arrays = shown;
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_list_reserve(khaoz_canvas_list_token list, const khaoz_canvas_list_room* room,
                                                  khaoz_canvas_refusal* refusal) {
    return call(0, refusal, [&] {
        const auto owner = lists().get(list);
        if (!room || room->size != sizeof(*room) || room->version != KHAOZ_CANVAS_LIST_VERSION)
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        owner->reserve(*room);
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_list_picture(khaoz_canvas_list_token list, const khaoz_canvas_picture* picture,
                                                  uint32_t* number, khaoz_canvas_refusal* refusal) {
    if (number)
        *number = 0;
    return call(0, refusal, [&] {
        const auto owner = lists().get(list);
        if (!picture || !number)
            throw input_failure{KHAOZ_CANVAS_REASON_DESCRIPTOR};
        *number = owner->picture(*picture);
    });
}

khaoz_status KHAOZ_CALL khaoz_canvas_list_clear(khaoz_canvas_list_token list, khaoz_canvas_refusal* refusal) {
    return call(0, refusal, [&] { lists().get(list)->clear(); });
}

khaoz_status KHAOZ_CALL khaoz_canvas_list_destroy(khaoz_canvas_list_token list, khaoz_canvas_refusal* refusal) {
    return call(0, refusal, [&] {
        const auto owner = lists().get(list);
        lists().erase(list);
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
