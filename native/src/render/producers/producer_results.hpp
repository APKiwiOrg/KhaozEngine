#pragma once

#include "khaoz/khaoz_producers.h"

#include <memory>
#include <type_traits>

namespace khaoz::render::producers {

/// The finished rows behind one token.
struct producer_result {
    producer_result() = default;
    producer_result(const producer_result&) = delete;
    producer_result& operator=(const producer_result&) = delete;
    virtual ~producer_result() = default;
};

/// Hands the rows to a new token. They end here when it cannot be made.
[[nodiscard]] khaoz_status keep_result(std::shared_ptr<const producer_result> rows, khaoz_producers_token& token);

/// A share of the rows behind a token, so its owner may end the token during the call.
[[nodiscard]] khaoz_status find_result(khaoz_producers_token token, std::shared_ptr<const producer_result>& rows);

/// Kept rows as the header declares them, null without one.
template <class Row, class Rows> [[nodiscard]] const Row* rows_of(const Rows& rows) noexcept {
    using kept = typename Rows::value_type;
    static_assert(sizeof(kept) % sizeof(Row) == 0 && alignof(kept) >= alignof(Row) &&
                  std::is_trivially_copyable_v<kept> && std::is_trivially_copyable_v<Row>);
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): The library's row types have the header's layout.
    return rows.empty() ? nullptr : reinterpret_cast<const Row*>(rows.data());
}

} // namespace khaoz::render::producers
