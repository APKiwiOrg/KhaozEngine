#pragma once

#include <cstdint>
#include <utility>

namespace khaoz::gpu::test {

class recorded_command_witness {
  public:
    void arm() {
        count_ = 0;
        armed_ = true;
    }

    uint32_t disarm() {
        armed_ = false;
        return std::exchange(count_, 0);
    }

    void count() {
        if (armed_)
            ++count_;
    }

    // An armed witness keeps a refused transfer away from the driver, so a failing row stays defined.
    bool forwards() {
        count();
        return !armed_;
    }

  private:
    uint32_t count_{};
    bool armed_{};
};

} // namespace khaoz::gpu::test
