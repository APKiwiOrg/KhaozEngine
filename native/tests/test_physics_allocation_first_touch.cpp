#include "physics/world/solver_allocator.hpp"

#include <cstdlib>
#include <string_view>
#include <thread>
#include <unistd.h>

// Clang calls this TLS runtime symbol on first touch. NOLINTNEXTLINE(bugprone-reserved-identifier)
extern "C" void* __emutls_get_address(void*) {
    constexpr char message[] = "Allocation probe: TLS storage requested after failure\n";
    (void)::write(STDERR_FILENO, message, sizeof(message) - 1);
    ::_exit(EXIT_FAILURE);
}

namespace {

void* refuse_allocation(size_t) { return nullptr; }

void touch_tls() {
    static thread_local volatile unsigned value = 0;
    value = 1;
    (void)value;
}

} // namespace

int main(int argc, char** argv) {
    if (argc != 2)
        return EXIT_FAILURE;
    const std::string_view mode(argv[1]);
    if (mode == "heap-control") {
        std::thread worker(touch_tls);
        worker.join();
        return EXIT_SUCCESS;
    }
    if (mode != "first-touch")
        return EXIT_FAILURE;

    khaoz::physics::install_solver_allocator({.allocate = refuse_allocation});
    std::thread worker([] { JPH::Free(JPH::Allocate(64)); });
    worker.join();
    return EXIT_SUCCESS;
}
