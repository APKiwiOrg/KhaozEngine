#pragma once

#include <Metal/Metal.hpp>
#include <doctest/doctest.h>

#include <cstdint>
#include <limits>

namespace khaoz::gpu::test {

struct shared_event_gate {
    NS::SharedPtr<MTL::SharedEvent> event;

    explicit shared_event_gate(MTL::Device& adapter) : event(NS::TransferPtr(adapter.newSharedEvent())) {
        REQUIRE(event.get() != nullptr);
    }

    ~shared_event_gate() {
        if (event)
            event->setSignaledValue(std::numeric_limits<uint64_t>::max());
    }

    void signal(uint64_t value) const { event->setSignaledValue(value); }

    void release() {
        event->setSignaledValue(1);
        event.reset();
    }
};

} // namespace khaoz::gpu::test
