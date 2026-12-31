#include "map_window_tokens.hpp"

#include "abi_guard.hpp"
#include "worldstore_tokens.hpp"

namespace khaoz::worlddata {
namespace {

auto& windows() {
    static token_table<map::window_owner, token_kind::prepared_window> table;
    return table;
}

} // namespace

khaoz_status map::publish_window(std::unique_ptr<window_plant_rows> plants, std::uint64_t& token) noexcept {
    token = 0;
    return abi::guard([&] { return windows().insert(std::make_shared<window_owner>(std::move(plants)), token); });
}

khaoz_status map::find_window(std::uint64_t token, std::shared_ptr<window_owner>& window) noexcept {
    return abi::guard([&] { return windows().acquire(token, window); });
}

khaoz_status map::release_window(std::uint64_t token) noexcept {
    return abi::guard([&] { return windows().erase(token); });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): a token and a chunk number, as in the C calls.
khaoz_status share_plant_chunk(std::uint64_t window, std::uint32_t chunk,
                               std::optional<prepared_plant_chunk>& share) noexcept {
    share.reset();
    return abi::guard([&] {
        std::shared_ptr<map::window_owner> owner;
        auto status = windows().acquire(window, owner);
        std::shared_ptr<const plant_chunk_view> rows;
        if (status == KHAOZ_OK)
            status = owner->share(chunk, rows);
        if (status == KHAOZ_OK)
            share = prepared_plant_chunk(std::move(rows));
        return status;
    });
}

} // namespace khaoz::worlddata
