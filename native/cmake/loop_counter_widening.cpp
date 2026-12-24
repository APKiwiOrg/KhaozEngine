#include <cstdint>

static std::uint64_t seen[4];
static int count = 0;

__declspec(noinline) static void record(std::uint64_t value) { seen[count++] = value; }

int main() {
    for (int i = -2; i <= 1; ++i)
        record(static_cast<std::uint32_t>(i));
    return seen[0] == 0xfffffffeu && seen[1] == 0xffffffffu && seen[2] == 0 && seen[3] == 1 ? 0 : 1;
}
