#pragma once

#include "font.hpp"

#include <map>
#include <memory>
#include <mutex>

namespace khaoz::render::text {

// The open fonts of the process. A font that a caller holds stays alive when its token is closed.
class font_registry {
  public:
    [[nodiscard]] khaoz_text_font_token add(std::shared_ptr<const font> value);
    [[nodiscard]] std::shared_ptr<const font> get(khaoz_text_font_token token) const;
    void close(khaoz_text_font_token token);

  private:
    mutable std::mutex mutex_;
    khaoz_text_font_token next_{1};
    std::map<khaoz_text_font_token, std::shared_ptr<const font>> fonts_;
};

[[nodiscard]] font_registry& fonts();

} // namespace khaoz::render::text
