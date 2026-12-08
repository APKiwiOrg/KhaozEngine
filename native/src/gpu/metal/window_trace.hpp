#pragma once

namespace MTL {
class CommandQueue;
}

namespace khaoz::metal {

class window_trace {
  public:
    bool active() const noexcept { return active_; }
    void start(MTL::CommandQueue&, const char* path) noexcept;
    void stop() noexcept;

  private:
    bool active_{};
};

} // namespace khaoz::metal
