#pragma once

namespace khaoz::test {

// CTest needs this code on the test as SKIP_RETURN_CODE. A process that ran several cases keeps its own result.
inline constexpr int skipped_case_exit_code = 77;

void skip_case(const char* reason);

} // namespace khaoz::test
