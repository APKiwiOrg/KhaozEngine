#include "uniform_front.hpp"

#include <cstring>

namespace khaoz::metal {

bool uniform_front::take(const buffer_use& target, std::span<const std::byte> bytes,
                         std::span<const buffer_use> recorded) {
    // A vertex or index fetch reads segment 0 whatever segment its list holds, so the claim does not guard it.
    constexpr auto fetched = gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX) | gpu::abi_u32(KHAOZ_GPU_BUFFER_INDEX);
    if (target.target->stride == 0 || (target.target->usage & fetched) != 0)
        return false;
    note(recorded);
    if (used_.any(target.target.get(), target.window.offset, target.window.end()))
        return false;
    const auto first_byte = bytes_.size();
    bytes_.insert(bytes_.end(), bytes.begin(), bytes.end());
    writes_.push_back({target, first_byte});
    return true;
}

void uniform_front::note(std::span<const buffer_use> recorded) {
    for (const auto& use : recorded.subspan(noted_)) {
        if (use.target->stride != 0)
            used_.mark(use.target.get(), use.window.offset, use.window.end());
    }
    noted_ = recorded.size();
}

void uniform_front::split(uniform_front& first, std::span<const buffer_use> recorded) {
    note(recorded);
    noted_ = 0;
    rejoin(first);
}

void uniform_front::rejoin(uniform_front& first) noexcept {
    writes_.swap(first.writes_);
    bytes_.swap(first.bytes_);
}

void uniform_front::land(std::vector<buffer_use>& uses) {
    for (auto& [target, first_byte] : writes_) {
        std::memcpy(target.target->contents + target.window.offset, &bytes_[first_byte], target.window.length);
        uses.push_back(std::move(target));
    }
    writes_.clear();
}

} // namespace khaoz::metal
