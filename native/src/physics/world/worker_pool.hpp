#pragma once

#include <memory>

namespace JPH {
class JobSystemThreadPool;
}

namespace khaoz::physics {

void initialize_worker_fp(int worker_index) noexcept;
std::unique_ptr<JPH::JobSystemThreadPool> make_worker_pool(int worker_count, bool instrument = false);

} // namespace khaoz::physics
