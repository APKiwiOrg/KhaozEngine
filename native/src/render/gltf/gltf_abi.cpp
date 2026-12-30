#include "gltf_abi.hpp"

#include "document.hpp"
#include "gltf_result.hpp"
#include "gltf_surfaces.hpp"

#include <atomic>
#include <cstring>
#include <map>
#include <memory>
#include <mutex>
#include <utility>

namespace khaoz::render::gltf::ffi {
namespace {

struct document_state {
    work_count work;
    opened_document opened;
    std::optional<loaded_document> loaded;
    std::optional<build_result> result;
    uint64_t binary_offset = 0;
    std::atomic_flag active;
};

class document_lease {
  public:
    explicit document_lease(document_state& state) noexcept : state_(state) {}
    document_lease(const document_lease&) = delete;
    document_lease& operator=(const document_lease&) = delete;
    document_lease(document_lease&&) = delete;
    document_lease& operator=(document_lease&&) = delete;
    ~document_lease() { state_.active.clear(std::memory_order_release); }

    document_state* operator->() noexcept { return &state_; }
    document_state& operator*() noexcept { return state_; }

  private:
    document_state& state_;
};

class documents {
  public:
    static documents& shared() {
        static documents registry;
        return registry;
    }

    khaoz_gltf_token insert(std::unique_ptr<document_state> state) {
        const std::lock_guard lock(mutex_);
        if (next_ == 0)
            fail(KHAOZ_GLTF_REASON_HOST_ALLOCATION, 0, 0, KHAOZ_ERROR_OUT_OF_MEMORY);
        const auto token = next_;
        entries_.emplace(token, std::move(state));
        ++next_;
        return token;
    }

    document_lease claim(khaoz_gltf_token token) {
        const std::lock_guard lock(mutex_);
        auto& state = *find(token)->second;
        if (state.active.test_and_set(std::memory_order_acquire))
            fail(KHAOZ_GLTF_REASON_BUSY, 0, 0, KHAOZ_ERROR_FAULTED);
        return document_lease{state};
    }

    void release(khaoz_gltf_token token) {
        std::unique_ptr<document_state> retired;
        {
            const std::lock_guard lock(mutex_);
            const auto position = find(token);
            if (position->second->active.test(std::memory_order_acquire))
                fail(KHAOZ_GLTF_REASON_BUSY, 0, 0, KHAOZ_ERROR_FAULTED);
            retired = std::move(position->second);
            entries_.erase(position);
        }
    }

  private:
    using table = std::map<khaoz_gltf_token, std::unique_ptr<document_state>>;

    table::iterator find(khaoz_gltf_token token) {
        const auto entry = entries_.find(token);
        if (entry == entries_.end())
            fail(KHAOZ_GLTF_REASON_STALE_TOKEN, 0, 0, KHAOZ_ERROR_STALE_HANDLE);
        return entry;
    }

    std::mutex mutex_;
    table entries_;
    khaoz_gltf_token next_ = 1;
};

void load(document_state& document, std::span<const std::span<const std::byte>> files) {
    work_count work = document.work;
    document.loaded.emplace(load_document(std::move(document.opened), files, work));
}

khaoz_gltf_range copy_text(uint8_t* text, uint32_t& start, std::string_view value) {
    const auto count = static_cast<uint32_t>(value.size());
    if (count != 0)
        std::memcpy(text + start, value.data(), count);
    const khaoz_gltf_range result{start, count};
    start += count;
    return result;
}

} // namespace
} // namespace khaoz::render::gltf::ffi

using namespace khaoz::render::gltf;
using namespace khaoz::render::gltf::ffi;

khaoz_status KHAOZ_CALL khaoz_gltf_open(const khaoz_gltf_open_desc* desc, khaoz_gltf_token* doc,
                                        khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto& token = required(doc);
        token = 0;
        const auto& options = descriptor(desc);
        constexpr uint32_t known_flags = KHAOZ_GLTF_OPEN_FILES | KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL;
        if ((options.flags & ~known_flags) != 0 || options.reserved != 0)
            fail(KHAOZ_GLTF_REASON_ARGUMENT);
        const auto file = bytes_of(options.file);
        auto state = std::make_unique<document_state>();
        const auto access = (options.flags & KHAOZ_GLTF_OPEN_FILES) != 0 ? file_access::files : file_access::none;
        state->opened = open_document(file, access, state->work);
        if (state->opened.binary)
            state->binary_offset = static_cast<uint64_t>(state->opened.binary->bytes().data() - file.data());
        if ((options.flags & KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL) != 0 && state->opened.requests.empty())
            load(*state, {});
        token = documents::shared().insert(std::move(state));
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_gltf_requests(khaoz_gltf_token doc, khaoz_gltf_request* rows, uint32_t capacity,
                                            uint8_t* text, uint32_t text_capacity, khaoz_gltf_request_counts* counts,
                                            khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto state = documents::shared().claim(doc);
        auto& output = required(counts);
        check_range(rows, capacity);
        check_range(text, text_capacity);
        const auto& requests = state->opened.requests;
        uint32_t length = 0;
        for (const auto& request : requests)
            length += static_cast<uint32_t>(request.path.size() + request.uri.size());
        output = {static_cast<uint32_t>(requests.size()), length};
        check_capacity(capacity, output.requests);
        check_capacity(text_capacity, output.text_bytes);
        uint32_t start = 0;
        for (std::size_t index = 0; index < requests.size(); ++index) {
            const auto& request = requests[index];
            const auto path = copy_text(text, start, request.path);
            const auto uri = copy_text(text, start, request.uri);
            rows[index] = {path, uri, request.levels_up, static_cast<uint32_t>(request.table), request.index};
        }
    });
}

khaoz_status KHAOZ_CALL khaoz_gltf_load(khaoz_gltf_token doc, const khaoz_gltf_file* files, uint32_t count,
                                        khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto state = documents::shared().claim(doc);
        check_range(files, count);
        if (state->loaded)
            fail(KHAOZ_GLTF_REASON_ALREADY_LOADED);
        const auto expected = state->opened.requests.size();
        if (count != expected)
            fail(KHAOZ_GLTF_REASON_ARGUMENT, count, expected);
        std::vector<std::span<const std::byte>> inputs;
        inputs.reserve(count);
        for (const auto& file : std::span{files, count})
            inputs.push_back(bytes_of(file));
        load(*state, inputs);
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_gltf_surfaces(khaoz_gltf_token doc, khaoz_gltf_image* images, uint32_t image_capacity,
                                            khaoz_gltf_material* materials, uint32_t material_capacity,
                                            khaoz_gltf_surface_counts* counts, khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto state = documents::shared().claim(doc);
        auto& output = required(counts);
        check_range(images, image_capacity);
        check_range(materials, material_capacity);
        if (!state->loaded)
            fail(KHAOZ_GLTF_REASON_NOT_LOADED);
        read_surfaces(*state->loaded, state->binary_offset, {images, image_capacity}, {materials, material_capacity},
                      output);
    });
}

khaoz_status KHAOZ_CALL khaoz_gltf_build(khaoz_gltf_token doc, const khaoz_gltf_build_desc* desc,
                                         khaoz_gltf_counts* counts, khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto state = documents::shared().claim(doc);
        auto& output = required(counts);
        const auto& options = descriptor(desc);
        if (!state->loaded)
            fail(KHAOZ_GLTF_REASON_NOT_LOADED);
        auto candidate = build(*state->loaded, options);
        output = candidate.counts;
        state->result.emplace(std::move(candidate));
    });
}

khaoz_status KHAOZ_CALL khaoz_gltf_read(khaoz_gltf_token doc, const khaoz_gltf_buffers* buffers,
                                        khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] {
        auto state = documents::shared().claim(doc);
        const auto& output = descriptor(buffers);
        if (!state->result)
            fail(KHAOZ_GLTF_REASON_NOT_BUILT);
        state->result->read(output);
    });
}

khaoz_status KHAOZ_CALL khaoz_gltf_release(khaoz_gltf_token doc, khaoz_gltf_refusal* refusal) {
    return enter(refusal, [&] { documents::shared().release(doc); });
}
