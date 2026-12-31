#include "producer_results.hpp"

#include "abi/abi_guard.hpp"
#include "abi/worldstore_tokens.hpp"

#include <utility>

namespace khaoz::render::producers {
namespace {

// Bits 36 to 39 stay clear of the physics kinds 1 to 4, whose tokens count through the bits above.
constexpr worlddata::token_kind result_kind{0x5000008000000000ULL};

using result_table = worlddata::token_table<const producer_result, result_kind>;

result_table& results() {
    static result_table table;
    return table;
}

} // namespace

khaoz_status keep_result(std::shared_ptr<const producer_result> rows, khaoz_producers_token& token) {
    return results().insert(std::move(rows), token);
}

khaoz_status find_result(khaoz_producers_token token, std::shared_ptr<const producer_result>& rows) {
    return results().acquire(token, rows);
}

} // namespace khaoz::render::producers

khaoz_status KHAOZ_CALL khaoz_producers_release(khaoz_producers_token token) {
    return khaoz::abi::guard([&] { return khaoz::render::producers::results().erase(token); });
}
