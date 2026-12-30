#include "khaoz/khaoz_map.h"

#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_outputs.hpp"
#include "utf8.hpp"
#include "worlddata/map/generation_identity.hpp"
#include "worlddata/map/refusal_record.hpp"
#include "worlddata/map/world_hash.hpp"
#include "worldstore_tokens.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cstdint>
#include <limits>
#include <mutex>
#include <new>
#include <optional>
#include <ranges>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>

namespace {

using namespace khaoz::worlddata;
using tiles::check_descriptor;
using tiles::output_range;

struct open_document {
    explicit open_document(std::unique_ptr<map::open_map> opened) : content(std::move(opened)) {}

    const std::unique_ptr<map::open_map> content;
    std::mutex reloading;
};

auto& documents() {
    static token_table<open_document, token_kind::map_document> table;
    return table;
}

auto& leases() {
    static token_table<const map::map_lease, token_kind::map_lease> table;
    return table;
}

auto& refusals() {
    static token_table<const map::map_tile_failure, token_kind::map_refusal> table;
    return table;
}

/// Clears the results when each of them has a place of its own, apart from every input.
template <class... Result> bool clear_results(std::initializer_list<output_range> inputs, Result*... results) noexcept {
    const std::array places{output_range(results)...};
    for (std::size_t i = 0; i < places.size(); ++i) {
        const auto meets = [&](output_range other) { return places[i].intersects(other); };
        if (places[i].bytes == 0 || !places[i].valid || std::ranges::any_of(inputs, meets) ||
            std::ranges::any_of(std::span(places).subspan(i + 1), meets))
            return false;
    }
    ((*results = {}), ...);
    return true;
}

output_range range_of(khaoz_map_text text) noexcept { return output_range(text.bytes, text.count); }

std::string_view text_of(khaoz_map_text text) noexcept {
    const void* bytes = text.bytes;
    return {static_cast<const char*>(bytes), text.count};
}

bool readable(khaoz_map_text text) noexcept {
    return tiles::valid_span(text.bytes, text.count) && khaoz::abi::valid_utf8(text_of(text));
}

std::optional<std::string_view> optional_text(khaoz_map_text text) noexcept {
    return text.bytes == nullptr ? std::nullopt : std::optional(text_of(text));
}

khaoz_status refuse(map::map_tile_failure failure, khaoz_map_refusal& result) {
    if (failure.first.reason == map::refusal_reason::out_of_memory)
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    khaoz_map_refusal summary{};
    summary.reason = static_cast<std::uint32_t>(failure.first.reason);
    summary.present = 1;
    summary.records = std::uint64_t{1} + failure.findings.size();
    const auto status =
        refusals().insert(std::make_shared<const map::map_tile_failure>(std::move(failure)), summary.detail);
    if (status == KHAOZ_OK)
        result = summary;
    return status;
}

khaoz_status refuse(map::refusal error, khaoz_map_refusal& result) {
    return refuse(map::map_tile_failure(std::move(error)), result);
}

khaoz_status give_lease(map::map_lease lease, khaoz_map_lease_info& info) {
    const auto generation = lease.generation();
    const auto status = leases().insert(std::make_shared<const map::map_lease>(std::move(lease)), info.lease);
    if (status == KHAOZ_OK)
        info.generation = generation;
    return status;
}

std::string finding_record(const map::map_tile_failure& failure, std::size_t index) {
    const auto finding = failure.findings[index];
    if (finding.reason == map::refusal_reason::out_of_memory)
        throw std::bad_alloc();
    return map::refusal_record(finding);
}

template <class Use> khaoz_status with_lease(khaoz_map_token token, Use use) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const map::map_lease> lease;
        if (const auto status = leases().acquire(token, lease); status != KHAOZ_OK)
            return status;
        return use(lease);
    });
}

/// The bytes of a digest that the map's own code wrote as 64 lower digits.
khaoz_map_digest digest_of(std::string_view digits) {
    khaoz_map_digest digest{};
    if (digits.size() != 2 * std::size(digest.bytes))
        throw std::logic_error("a digest of a map has 64 digits");
    for (std::size_t i = 0; i < std::size(digest.bytes); ++i) {
        const auto pair = digits.substr(2 * i, 2);
        const auto [end, error] = std::from_chars(pair.data(), pair.data() + pair.size(), digest.bytes[i], 16);
        if (error != std::errc() || end != pair.data() + pair.size())
            throw std::logic_error("a digest of a map is written in hexadecimal digits");
    }
    return digest;
}

struct digest_answer {
    khaoz_map_digest_result& result;
    khaoz_map_refusal& refusal;

    khaoz_status operator()(const std::string& digits) const {
        result.digest = digest_of(digits);
        result.present = 1;
        return KHAOZ_OK;
    }
    khaoz_status operator()(map::no_digest) const noexcept { return KHAOZ_OK; }
    khaoz_status operator()(const map::digest_refusal& error) const { return refuse(*error.detail, refusal); }
    khaoz_status operator()(map::refusal& error) const { return refuse(std::move(error), refusal); }
    khaoz_status operator()(map::map_tile_failure& error) const { return refuse(std::move(error), refusal); }
};

khaoz_status answer_digest(const std::shared_ptr<const map::map_lease>& lease, const khaoz_map_digest_desc& desc,
                           digest_answer answer) {
    const auto& picture = lease->picture();
    switch (desc.kind) {
    case KHAOZ_MAP_DIGEST_MANIFEST:
        return std::visit(answer, picture.root->manifest_digest());
    case KHAOZ_MAP_DIGEST_ROOT:
        return std::visit(answer, picture.root->native_digest());
    case KHAOZ_MAP_DIGEST_WORLD: {
        auto world = map::hash_map_world(*picture.root, picture.form);
        return std::visit(answer, world);
    }
    case KHAOZ_MAP_DIGEST_IDENTITY: {
        const map::authored_options options{optional_text(desc.builder_id), desc.builder_version,
                                            optional_text(desc.options_hash), desc.resolver_version};
        auto identity = map::hash_generation_identity(map::map_lease::of(lease), text_of(desc.closure), options);
        return std::visit(answer, identity);
    }
    default:
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
}

map::open_map_result open(const khaoz_map_open_desc& desc) noexcept {
    const auto content = text_of(desc.content);
    switch (desc.source) {
    case KHAOZ_MAP_SOURCE_FOLDER:
        return map::open_map::from_folder(content);
    case KHAOZ_MAP_SOURCE_FILE:
        return map::open_map::from_file(content);
    default:
        return map::open_map::from_memory(content);
    }
}

/// A path is text without a zero. The bytes of a map are the reader's to judge.
bool openable(const khaoz_map_open_desc& desc) noexcept {
    if (desc.reserved != 0 || desc.source > KHAOZ_MAP_SOURCE_BYTES)
        return false;
    if (desc.source == KHAOZ_MAP_SOURCE_BYTES)
        return tiles::valid_span(desc.content.bytes, desc.content.count);
    return desc.content.count != 0 && readable(desc.content) &&
           text_of(desc.content).find('\0') == std::string_view::npos;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_map_open(const khaoz_map_open_desc* desc, khaoz_map_token* document,
                                       khaoz_map_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    const bool sized = tiles::sized_descriptor(desc);
    if (!clear_results({output_range(desc), sized ? range_of(desc->content) : output_range()}, document, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(desc); status != KHAOZ_OK)
        return status;
    if (!openable(*desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        auto opened = open(*desc);
        if (auto* refused = std::get_if<map::refusal>(&opened))
            return refuse(std::move(*refused), *refusal);
        return documents().insert(
            std::make_shared<open_document>(std::move(*std::get_if<std::unique_ptr<map::open_map>>(&opened))),
            *document);
    });
}

khaoz_status KHAOZ_CALL khaoz_map_close(khaoz_map_token document) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return documents().erase(document); });
}

khaoz_status KHAOZ_CALL khaoz_map_lease_current(khaoz_map_token document, khaoz_map_lease_info* info) {
    const khaoz::fp::FpScope scope;
    if (!clear_results({}, info))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<open_document> owner;
        if (const auto status = documents().acquire(document, owner); status != KHAOZ_OK)
            return status;
        return give_lease(owner->content->lease(), *info);
    });
}

khaoz_status KHAOZ_CALL khaoz_map_reload(khaoz_map_token document, khaoz_map_lease_info* info,
                                         khaoz_map_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    if (!clear_results({}, info, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<open_document> owner;
        if (const auto status = documents().acquire(document, owner); status != KHAOZ_OK)
            return status;
        const std::scoped_lock one_at_a_time(owner->reloading);
        auto shown = owner->content->reload();
        if (auto* refused = std::get_if<map::refusal>(&shown))
            return refuse(std::move(*refused), *refusal);
        return give_lease(std::move(*std::get_if<map::map_lease>(&shown)), *info);
    });
}

khaoz_status KHAOZ_CALL khaoz_map_release_lease(khaoz_map_token lease) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return leases().erase(lease); });
}

khaoz_status KHAOZ_CALL khaoz_map_read_facts(khaoz_map_token token, khaoz_map_facts* facts) {
    const khaoz::fp::FpScope scope;
    if (!clear_results({}, facts))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_lease(token, [&](const std::shared_ptr<const map::map_lease>& lease) -> khaoz_status {
        const auto& picture = lease->picture();
        const auto& root = *picture.root;
        // The reader takes no file above 128 MiB, so every count of its rows fits.
        khaoz_map_facts read{};
        read.generation = lease->generation();
        read.snapshot = digest_of(std::string_view(picture.snapshot_id).substr(picture.snapshot_id.find(':') + 1));
        read.tiles = static_cast<std::uint32_t>(root.tiles().size());
        read.directory_pages = static_cast<std::uint32_t>(root.directory().size());
        read.surfaces = static_cast<std::uint32_t>(root.surfaces().size());
        read.patches = static_cast<std::uint32_t>(root.patches().size());
        read.version = root.version();
        read.scheme_version = root.scheme_version();
        read.tile_size = root.tile_size();
        read.sculpt_cell_size = root.sculpt_cell_size();
        read.one_file = picture.form == map::root_form::document ? 1 : 0;
        *facts = read;
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_map_read_digest(khaoz_map_token token, const khaoz_map_digest_desc* desc,
                                              khaoz_map_digest_result* result, khaoz_map_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    std::array<output_range, 4> inputs{output_range(desc)};
    if (tiles::sized_descriptor(desc)) {
        inputs[1] = range_of(desc->closure);
        inputs[2] = range_of(desc->builder_id);
        inputs[3] = range_of(desc->options_hash);
    }
    if (!clear_results({inputs[0], inputs[1], inputs[2], inputs[3]}, result, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(desc); status != KHAOZ_OK)
        return status;
    if (desc->reserved != 0 || !readable(desc->closure) || !readable(desc->builder_id) || !readable(desc->options_hash))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_lease(token, [&](const std::shared_ptr<const map::map_lease>& lease) {
        return answer_digest(lease, *desc, {*result, *refusal});
    });
}

khaoz_status KHAOZ_CALL khaoz_map_read_tiles(khaoz_map_token token, const khaoz_map_tile_buffers* buffers,
                                             khaoz_map_tile_counts* counts) {
    const khaoz::fp::FpScope scope;
    output_range rows;
    output_range text;
    if (tiles::sized_descriptor(buffers)) {
        rows = output_range(buffers->rows, buffers->row_capacity);
        text = output_range(buffers->text, buffers->text_capacity);
    }
    if (!clear_results({output_range(buffers), rows, text}, counts))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (const auto status = check_descriptor(buffers); status != KHAOZ_OK)
        return status;
    if (!rows.valid || !text.valid || rows.intersects(text) || rows.intersects(output_range(buffers)) ||
        text.intersects(output_range(buffers)))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return with_lease(token, [&](const std::shared_ptr<const map::map_lease>& lease) -> khaoz_status {
        const auto tiles_of_root = lease->picture().root->tiles();
        std::size_t characters = 0;
        for (const auto& tile : tiles_of_root)
            characters += tile.hash.size();
        *counts = {static_cast<std::uint32_t>(tiles_of_root.size()), static_cast<std::uint32_t>(characters)};
        if (buffers->row_capacity < counts->rows || buffers->text_capacity < counts->text)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        auto* row = buffers->rows;
        std::uint32_t at = 0;
        for (const auto& tile : tiles_of_root) {
            const auto length = static_cast<std::uint32_t>(tile.hash.size());
            *row++ = {tile.x, tile.z, at, length};
            std::ranges::copy(tile.hash, buffers->text + at);
            at += length;
        }
        return KHAOZ_OK;
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The public C ABI fixes this parameter order.
khaoz_status KHAOZ_CALL khaoz_map_read_refusal(khaoz_map_token detail, uint64_t record, uint8_t* dst, uint32_t capacity,
                                               uint32_t* required) {
    const khaoz::fp::FpScope scope;
    const output_range destination(dst, capacity);
    if (!destination.valid || !clear_results({destination}, required))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    return khaoz::abi::guard([&]() -> khaoz_status {
        std::shared_ptr<const map::map_tile_failure> failure;
        if (const auto status = refusals().acquire(detail, failure); status != KHAOZ_OK)
            return status;
        if (record > failure->findings.size())
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto bytes = record == 0 ? map::refusal_record(failure->first) : finding_record(*failure, record - 1);
        if (bytes.size() > std::numeric_limits<std::uint32_t>::max())
            return KHAOZ_ERROR_UNSUPPORTED;
        *required = static_cast<std::uint32_t>(bytes.size());
        if (capacity < *required)
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        std::ranges::copy(bytes, dst);
        return KHAOZ_OK;
    });
}

khaoz_status KHAOZ_CALL khaoz_map_release_refusal(khaoz_map_token detail) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return refusals().erase(detail); });
}
