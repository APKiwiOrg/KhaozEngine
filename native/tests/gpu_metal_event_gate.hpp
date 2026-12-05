#pragma once

#include <Metal/Metal.hpp>
#include <doctest/doctest.h>

namespace khaoz::gpu::test {

struct shared_event_gate {
    NS::SharedPtr<MTL::SharedEvent> event;

    explicit shared_event_gate(MTL::Device& adapter) : event(NS::TransferPtr(adapter.newSharedEvent())) {
        REQUIRE(event.get() != nullptr);
    }

    ~shared_event_gate() {
        if (event)
            event->setSignaledValue(1);
    }

    void release() {
        event->setSignaledValue(1);
        event.reset();
    }
};

} // namespace khaoz::gpu::test
