#pragma once

#include <Metal/Metal.hpp>

#include <cstdint>

namespace khaoz::gpu::test {

// Counts the render or compute commands one open encoder receives, whichever selector sends them.
class metal_command_witness {
  public:
    explicit metal_command_witness(MTL::CommandEncoder& encoder);
    ~metal_command_witness();
    metal_command_witness(const metal_command_witness&) = delete;
    metal_command_witness& operator=(const metal_command_witness&) = delete;

    template <class Record> uint32_t count(Record record) {
        commands_ = 0;
        record();
        return commands_;
    }

  private:
    void* encoder_;
    void* driver_class_;
    void (*forward_)(){};
    uint32_t commands_{};
};

} // namespace khaoz::gpu::test
