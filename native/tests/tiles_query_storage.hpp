#pragma once

#include "khaoz/khaoz_tiles.h"
#include "tiles_product_fixture.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <limits>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

/// The checks that every export with one request and one result record shares.
namespace khaoz::test::query {

template <class Request, class Result>
using query_export = khaoz_status(KHAOZ_CALL*)(khaoz_worldstore_token, const khaoz_tiles_read_context*, const Request*,
                                               Result*, khaoz_tiles_product_outcome*, khaoz_tiles_refusal*);

/// Where each argument of one call lies in an arena. The records are the result, the outcome and the refusal.
struct call_storage {
    static constexpr std::size_t context = 0, request = 64, result = 192, outcome = 256, refusal = 320, bytes = 384,
                                 absent = std::numeric_limits<std::size_t>::max();

    std::string_view name;
    std::array<std::size_t, 3> records{result, outcome, refusal};
    std::array<bool, 3> clears{true, true, true};
    std::size_t context_place = context, request_place = request;

    template <class T> static T* place(arena& storage, std::size_t offset) {
        return offset == absent ? nullptr : storage.at<T>(offset);
    }
};

/// A refused call clears every record that shares no byte with another argument and leaves all other bytes alone.
template <class Request, class Result>
void check_storage(query_export<Request, Result> call, const product_publication& world, Request request,
                   const Result& result) {
    using at = call_storage;
    constexpr std::array<std::size_t, 3> sizes{sizeof(Result), sizeof(khaoz_tiles_product_outcome),
                                               sizeof(khaoz_tiles_refusal)};
    constexpr std::size_t context_end = at::context + sizeof(khaoz_tiles_read_context),
                          request_end = at::request + sizeof(Request), last_eight = (request_end - 1) / 8 * 8;
    const std::vector<call_storage> refused{
        {"result in the context", {context_end - 4, at::outcome, at::refusal}, {false, true, true}},
        {"outcome in the context", {at::result, context_end - 4, at::refusal}, {true, false, true}},
        {"refusal in the context", {at::result, at::outcome, context_end - 8}, {true, true, false}},
        {"result in the request", {request_end - 4, at::outcome, at::refusal}, {false, true, true}},
        {"outcome in the request", {at::result, request_end - 4, at::refusal}, {true, false, true}},
        {"refusal in the request", {at::result, at::outcome, last_eight}, {true, true, false}},
        {"result in the outcome", {at::outcome + sizes[1] - 4, at::outcome, at::refusal}, {false, false, true}},
        {"result in the refusal", {at::refusal + sizes[2] - 4, at::outcome, at::refusal}, {false, true, false}},
        {"outcome in the refusal", {at::result, at::refusal + 24, at::refusal}, {true, false, false}},
        {"misaligned result", {at::result + 2, at::outcome, at::refusal}, {false, true, true}},
        {"misaligned outcome", {at::result, at::outcome + 2, at::refusal}, {true, false, true}},
        {"misaligned refusal", {at::result, at::outcome, at::refusal + 4}, {true, true, false}},
        {"no result", {at::absent, at::outcome, at::refusal}, {false, true, true}},
        {"no outcome", {at::result, at::absent, at::refusal}, {true, false, true}},
        {"no refusal", {at::result, at::outcome, at::absent}, {true, true, false}},
        {"no context", {at::result, at::outcome, at::refusal}, {true, true, true}, at::absent},
        {"no request", {at::result, at::outcome, at::refusal}, {true, true, true}, at::context, at::absent},
    };
    auto context = world.context;
    const auto check = [&](const call_storage& tried, khaoz_status status) {
        CAPTURE(tried.name);
        arena storage(at::bytes);
        storage.put(at::context, context);
        storage.put(at::request, request);
        auto wanted = storage;
        for (std::size_t i = 0; i < sizes.size(); ++i)
            if (tried.clears.at(i))
                wanted.clear(tried.records.at(i), sizes.at(i));
        if (status == KHAOZ_OK)
            wanted.put(at::result, result);
        CHECK(call(world.lease.token, at::place<khaoz_tiles_read_context>(storage, tried.context_place),
                   at::place<Request>(storage, tried.request_place), at::place<Result>(storage, tried.records[0]),
                   at::place<khaoz_tiles_product_outcome>(storage, tried.records[1]),
                   at::place<khaoz_tiles_refusal>(storage, tried.records[2])) == status);
        CHECK((storage.bytes() == wanted.bytes()));
    };
    check({"apart"}, KHAOZ_OK);
    for (const auto& tried : refused)
        check(tried, KHAOZ_ERROR_INVALID_ARGUMENT);
    --request.byte_size;
    check({"short request"}, KHAOZ_ERROR_INVALID_ARGUMENT);
    ++request.byte_size;
    ++request.abi_version;
    check({"other ABI version"}, KHAOZ_ERROR_UNSUPPORTED);
    --request.abi_version;
    --context.byte_size;
    check({"short context"}, KHAOZ_ERROR_INVALID_ARGUMENT);
}

} // namespace khaoz::test::query
