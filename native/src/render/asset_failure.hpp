#pragma once

#include "khaoz/khaoz_assets.h"

#include <exception>

namespace khaoz::render {

struct asset_values {
    uint64_t expected{};
    uint64_t actual{};
    uint32_t field{};
};

class asset_failure final : public std::exception {
  public:
    asset_failure(khaoz_status status, khaoz_assets_reason reason, const char* message,
                  asset_values values = {}) noexcept
        : status(status), reason(reason), values(values), message_(message) {}

    [[nodiscard]] const char* what() const noexcept override { return message_; }

    const khaoz_status status;
    const khaoz_assets_reason reason;
    const asset_values values;

  private:
    const char* message_;
};

} // namespace khaoz::render
