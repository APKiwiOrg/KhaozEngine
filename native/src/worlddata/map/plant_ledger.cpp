#include "plant_ledger.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool plant_ledger::settle(std::int64_t beyond) noexcept {
    if (admission_ == nullptr || refused_)
        return !refused_;
    // The refused scope is in the work of the chunk, but was never opened.
    const auto scopes = std::min<std::int64_t>(work_.prepare_scopes, scope_limit_);
    const auto faces = std::max(work_.faces, faces_);
    refused_ = admission_->count_work(
        {static_cast<std::int32_t>(scopes - scopes_), static_cast<std::uint64_t>(faces - faces_ + beyond)});
    scopes_ = scopes;
    faces_ = faces;
    return !refused_;
}

void plant_ledger::refuse(const refusal& detail) noexcept {
    if (!refused_)
        refused_ = detail;
}

} // namespace khaoz::worlddata::map
