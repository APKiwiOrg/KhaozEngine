#pragma once

#include "khaoz/worlddata/terrain_read.hpp"

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <latch>
#include <memory>
#include <utility>

namespace khaoz::test {

struct allocation_probe {
    std::size_t bytes;
    void (*observe)(void*);
    void* context;
    std::size_t skip = 0;
    allocation_probe* next = nullptr;
};

inline thread_local allocation_probe* active_allocation_probe = nullptr;

enum class chunk_read_event : std::uint8_t { pending, returned, height_reserve, joined };

class chunk_read_milestone {
  public:
    void signal(chunk_read_event event) noexcept {
        auto pending = chunk_read_event::pending;
        if (event_.compare_exchange_strong(pending, event))
            reached_.count_down();
    }

    chunk_read_event wait() const noexcept {
        reached_.wait();
        return event_.load();
    }

  private:
    std::atomic<chunk_read_event> event_{chunk_read_event::pending};
    std::latch reached_{1};
};

inline thread_local chunk_read_milestone* observed_chunk_read = nullptr;

class chunk_build_gate {
  public:
    void open() {
        if (!std::exchange(opened_, true))
            release_.count_down();
    }

    void wait() const { release_.wait(); }

  private:
    std::latch release_{1};
    bool opened_ = false;
};

struct release_chunk_build_on_exit {
    chunk_build_gate& gate;
    ~release_chunk_build_on_exit() { gate.open(); }
};

struct chunk_read {
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::shared_ptr<const worlddata::terrain::chunk_sample_grid> grid;
    worlddata::terrain::chunk_sample_refusal refusal{};

    void run(worlddata::terrain::chunk_sample_cache& cache, const worlddata::version_lease& snapshot,
             worlddata::terrain::chunk_grid_request request) noexcept {
        status = worlddata::terrain::read_chunk_samples(cache, snapshot, request, grid, refusal);
    }
};

struct observed_chunk_reader {
    chunk_read result;
    chunk_read_milestone milestone;

    void run(worlddata::terrain::chunk_sample_cache& cache, const worlddata::version_lease& snapshot,
             worlddata::terrain::chunk_grid_request request, allocation_probe* probe = nullptr) noexcept {
        observed_chunk_read = &milestone;
        active_allocation_probe = probe;
        result.run(cache, snapshot, request);
        active_allocation_probe = nullptr;
        observed_chunk_read = nullptr;
        milestone.signal(chunk_read_event::returned);
    }
};

} // namespace khaoz::test
