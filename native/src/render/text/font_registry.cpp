#include "font_registry.hpp"

#include "font_refusal.hpp"

#include <utility>

namespace khaoz::render::text {

khaoz_text_font_token font_registry::add(std::shared_ptr<const font> value) {
    const std::lock_guard lock(mutex_);
    const auto token = next_;
    fonts_.emplace(token, std::move(value));
    ++next_;
    return token;
}

std::shared_ptr<const font> font_registry::get(khaoz_text_font_token token) const {
    const std::lock_guard lock(mutex_);
    const auto found = fonts_.find(token);
    if (found == fonts_.end())
        throw refused{KHAOZ_TEXT_REASON_TOKEN};
    return found->second;
}

void font_registry::close(khaoz_text_font_token token) {
    std::shared_ptr<const font> last;
    const std::lock_guard lock(mutex_);
    const auto found = fonts_.find(token);
    if (found == fonts_.end())
        throw refused{KHAOZ_TEXT_REASON_TOKEN};
    last = std::move(found->second);
    fonts_.erase(found);
}

font_registry& fonts() {
    static font_registry value;
    return value;
}

} // namespace khaoz::render::text
