#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "worlddata/nav/map_admission.hpp"
#include "worlddata/nav/map_handles.hpp"
#include "worldstore_tokens.hpp"

namespace khaoz::worlddata::nav {
namespace {
token_table<const view, token_kind::nav_map> views;
}

khaoz_status acquire_view(khaoz_worldstore_token token, std::shared_ptr<const view>& held) {
    return views.acquire(token, held);
}

khaoz_status store_view(std::shared_ptr<const view> value, khaoz_worldstore_token& token) {
    return views.insert(std::move(value), token);
}
} // namespace khaoz::worlddata::nav

using namespace khaoz::worlddata::nav;

khaoz_status KHAOZ_CALL khaoz_nav_map_create(const khaoz_nav_map_desc* desc, khaoz_worldstore_token* token) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const output_range output(token);
        if (!output.valid || output.intersects(output_range(desc)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = khaoz::worlddata::tiles::check_descriptor(desc); status != KHAOZ_OK) {
            *token = 0;
            return status;
        }
        if (!valid_map_spans(*desc, output))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        *token = 0;
        std::shared_ptr<const map> owner;
        if (const auto status = make_map(*desc, owner); status != KHAOZ_OK)
            return status;
        return store_view(std::make_shared<view>(view{std::move(owner), 0}), *token);
    });
}

khaoz_status KHAOZ_CALL khaoz_nav_map_release(khaoz_worldstore_token token) {
    return khaoz::abi::guard([&] { return khaoz::worlddata::nav::views.erase(token); });
}
