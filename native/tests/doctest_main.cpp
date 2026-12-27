#include "doctest_skip.hpp"

#include <charconv>
#include <cstdio>
#include <cstdlib>
#include <exception>
#include <iostream>
#include <string_view>
#include <system_error>

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <csignal>
#include <cwchar>
// doctest ends a crashed process with exit(1), which leaves Windows nothing to dump.
#define DOCTEST_CONFIG_NO_WINDOWS_SEH
#endif

#define DOCTEST_CONFIG_IMPLEMENT
#include <doctest/doctest.h>

namespace {
struct CaseCounter final : doctest::IReporter {
    inline static unsigned completed = 0;
    // Only Windows reads it.
    [[maybe_unused]] inline static const char* running = nullptr;

    explicit CaseCounter(const doctest::ContextOptions&) {}

    void report_query(const doctest::QueryData&) override {}
    void test_run_start() override { completed = 0; }
    void test_run_end(const doctest::TestRunStats&) override {}
    void test_case_start(const doctest::TestCaseData& data) override { running = data.m_name; }
    void test_case_reenter(const doctest::TestCaseData&) override {}
    void test_case_end(const doctest::CurrentTestCaseStats&) override {
        ++completed;
        running = nullptr;
    }
    void test_case_exception(const doctest::TestCaseException&) override {}
    void subcase_start(const doctest::SubcaseSignature&) override {}
    void subcase_end() override {}
    void log_assert(const doctest::AssertData&) override {}
    void log_message(const doctest::MessageData&) override {}
    void test_case_skipped(const doctest::TestCaseData&) override {}
};

DOCTEST_REGISTER_LISTENER("khaoz-case-counter", 0, CaseCounter);

bool case_skipped = false;

bool matches_case_count(std::string_view expected) {
    if (expected == "nonempty") {
        return CaseCounter::completed > 0;
    }

    unsigned exact_count = 0;
    const auto [end, error] = std::from_chars(expected.data(), expected.data() + expected.size(), exact_count);
    return error == std::errc{} && end == expected.data() + expected.size() && exact_count > 0 &&
           CaseCounter::completed == exact_count;
}

#if defined(_WIN32)
void name_crashed_case() {
    std::fprintf(stderr, "Crashed in test case: %s\n", CaseCounter::running ? CaseCounter::running : "none");
}

LONG WINAPI leave_crash_to_windows(EXCEPTION_POINTERS*) {
    name_crashed_case();
    return EXCEPTION_CONTINUE_SEARCH;
}

// scripts/windows-page-heap.ps1 names the one program that Windows has a dump folder for.
bool leaves_a_dump() {
    wchar_t wanted[MAX_PATH]{};
    wchar_t path[MAX_PATH]{};
    GetEnvironmentVariableW(L"KHAOZ_TEST_CRASH_DUMPS", wanted, MAX_PATH);
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    const wchar_t* folder_end = std::wcsrchr(path, L'\\');
    return folder_end && _wcsicmp(folder_end + 1, wanted) == 0;
}

// A dialog would wait for a click until the job's time limit.
void route_crashes() {
    const bool dumps = leaves_a_dump();
    const UINT quiet = SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX;
    SetErrorMode(dumps ? quiet : quiet | SEM_NOGPFAULTERRORBOX);
    SetUnhandledExceptionFilter(leave_crash_to_windows);
    std::signal(SIGABRT, [](int) { name_crashed_case(); });
    _set_error_mode(_OUT_TO_STDERR);
    _set_abort_behavior(dumps ? _CALL_REPORTFAULT : 0, _WRITE_ABORT_MSG | _CALL_REPORTFAULT);
    // A stack overflow leaves the filter no room to print otherwise.
    ULONG room = 32 * 1024;
    SetThreadStackGuarantee(&room);
}
#endif
} // namespace

void khaoz::test::skip_case(const char* reason) {
    std::cout << "Skipped: " << reason << '\n';
    case_skipped = true;
}

int main(int argc, char** argv) try {
#if defined(_WIN32)
    route_crashes();
#endif
    constexpr std::string_view prefix = "--khaoz-expect-cases=";
    std::string_view option = argc > 1 ? argv[1] : "";
    doctest::Context context(argc, argv);
    const int result = context.run();
    if (result == 0 && option.starts_with(prefix)) {
        option.remove_prefix(prefix.size());
        if (!matches_case_count(option)) {
            std::cerr << "Expected " << option << " doctest cases, ran " << CaseCounter::completed << '\n';
            return EXIT_FAILURE;
        }
    }
    if (result == 0 && case_skipped && CaseCounter::completed == 1)
        return khaoz::test::skipped_case_exit_code;
    return result;
} catch (const std::exception& error) {
    std::fprintf(stderr, "Doctest runner failed with %s\n", error.what());
    return EXIT_FAILURE;
} catch (...) {
    std::fputs("Doctest runner failed with an unknown exception\n", stderr);
    return EXIT_FAILURE;
}
