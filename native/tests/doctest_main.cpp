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

#include <crtdbg.h>
#include <csignal>
// doctest ends a crashed process with exit(1), which leaves Windows nothing to dump.
#define DOCTEST_CONFIG_NO_WINDOWS_SEH
#endif

#define DOCTEST_CONFIG_IMPLEMENT
#include <doctest/doctest.h>

namespace {
struct CaseCounter final : doctest::IReporter {
    inline static unsigned completed = 0;
    inline static const char* running = nullptr;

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

// A dialog would wait for a click until the job's time limit. scripts/windows-page-heap.ps1 asks for the dumps.
void route_crashes() {
    const bool dumps = GetEnvironmentVariableW(L"KHAOZ_TEST_CRASH_DUMPS", nullptr, 0) != 0;
    const UINT quiet = SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX;
    SetErrorMode(dumps ? quiet : quiet | SEM_NOGPFAULTERRORBOX);
    SetUnhandledExceptionFilter(leave_crash_to_windows);
    std::signal(SIGABRT, [](int) { name_crashed_case(); });
    _set_error_mode(_OUT_TO_STDERR);
    _set_abort_behavior(dumps ? _CALL_REPORTFAULT : 0, _WRITE_ABORT_MSG | _CALL_REPORTFAULT);
    _CrtSetReportMode(_CRT_ASSERT, _CRTDBG_MODE_FILE | _CRTDBG_MODE_DEBUG);
    _CrtSetReportFile(_CRT_ASSERT, _CRTDBG_FILE_STDERR);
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
