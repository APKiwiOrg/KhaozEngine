#pragma once

#include <cstdint>
#include <utility>

namespace khaoz::gpu::test {

class recorded_command_witness {
  public:
    // A withholding witness keeps a refused transfer away from the driver, so a failing row stays defined.
    void arm(bool withhold) {
        commands_ = 0;
        transfers_ = 0;
        withhold_ = withhold;
        armed_ = true;
    }

    // Copies, blits and resolves in the high half. The low half adds barriers, binds, dynamic state and draws.
    uint32_t disarm() {
        armed_ = false;
        return std::exchange(transfers_, 0) << 16u | std::exchange(commands_, 0);
    }

    void count() {
        if (armed_)
            ++commands_;
    }

    bool forwards_barrier() {
        count();
        return !(armed_ && withhold_);
    }

    bool forwards_transfer() {
        if (armed_)
            ++transfers_;
        return forwards_barrier();
    }

  private:
    uint32_t commands_{};
    uint32_t transfers_{};
    bool withhold_{};
    bool armed_{};
};

} // namespace khaoz::gpu::test
