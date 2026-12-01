#include "last_error.hpp"

#include "khaoz/khaoz_core.h"

#include <algorithm>
#include <string_view>

#if defined(_WIN32)
#include <string>
#else
#include "thread_error_fallback.hpp"

#include <pthread.h>
#include <string.h>

#include <atomic>
#include <cstdlib>
#include <memory>
#endif

#if defined(__linux__)
constinit thread_local bool khaoz::abi::ThreadErrorFallback::active_ = false;
#endif

namespace {

constexpr std::string_view storage_failure = "Unable to store the exception message";

constexpr char invalid_utf8[] = "The native diagnostic has invalid UTF-8";

bool valid_utf8(std::string_view bytes) noexcept {
    while (!bytes.empty()) {
        const auto lead = static_cast<unsigned char>(bytes.front());
        bytes.remove_prefix(1);
        if (lead < 0x80) {
            continue;
        }
        if (lead < 0xC2 || lead > 0xF4) {
            return false;
        }

        const std::size_t trailing = lead < 0xE0 ? 1 : (lead < 0xF0 ? 2 : 3);
        if (bytes.size() < trailing) {
            return false;
        }
        const auto first = static_cast<unsigned char>(bytes.front());
        if ((lead == 0xE0 && first < 0xA0) || (lead == 0xED && first >= 0xA0) || (lead == 0xF0 && first < 0x90) ||
            (lead == 0xF4 && first >= 0x90)) {
            return false;
        }
        for (std::size_t i = 0; i < trailing; ++i) {
            const auto continuation = static_cast<unsigned char>(bytes[i]);
            if (continuation < 0x80 || continuation > 0xBF) {
                return false;
            }
        }
        bytes.remove_prefix(trailing);
    }
    return true;
}

#if defined(_WIN32)
thread_local std::string last_error;
thread_local bool error_storage_failed = false;
#else
using ErrorMessage = std::unique_ptr<char, decltype(&std::free)>;

// POSIX thread-specific slots report allocation failure without entering the loader's TLS resolver.
class ThreadErrors {
  public:
    ThreadErrors() noexcept : message_key_valid_(pthread_key_create(&message_key_, std::free) == 0) {}

    ~ThreadErrors() {
        // Thread exit can race dlclose. Published slots stay registered so libc
        // can finish their cleanup without calling back into this library.
        if (message_key_valid_ && !published_.load(std::memory_order_relaxed)) {
            pthread_key_delete(message_key_);
        }
    }

    void record(const char* message) noexcept {
        if (!message_key_valid_) {
            fallback_.record();
            return;
        }
        auto* previous = static_cast<char*>(pthread_getspecific(message_key_));
        auto* replacement = ::strdup(message);
        if (pthread_setspecific(message_key_, replacement) != 0) {
            const ErrorMessage uninstalled(replacement, std::free);
            fallback_.record();
            return;
        }
        const ErrorMessage old_message(previous, std::free);
        if (replacement == nullptr) {
            fallback_.record();
            return;
        }
        published_.store(true, std::memory_order_relaxed);
        fallback_.clear();
    }

    [[nodiscard]] std::string_view message() const noexcept {
        if (fallback_.active()) {
            return storage_failure;
        }
        if (message_key_valid_) {
            if (const auto* value = static_cast<const char*>(pthread_getspecific(message_key_))) {
                return value;
            }
        }
        return {};
    }

  private:
    khaoz::abi::ThreadErrorFallback fallback_;
    pthread_key_t message_key_{};
    bool message_key_valid_;
    std::atomic<bool> published_{false};
};

ThreadErrors last_error;
#endif

} // namespace

void khaoz::abi::set_last_error(const char* message) noexcept {
    const char* diagnostic = valid_utf8(message) ? message : invalid_utf8;
#if defined(_WIN32)
    try {
        last_error.assign(diagnostic);
        error_storage_failed = false;
    } catch (...) {
        // Error reporting must still work when copying the diagnostic fails.
        error_storage_failed = true;
    }
#else
    last_error.record(diagnostic);
#endif
}

uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap) {
#if defined(_WIN32)
    std::string_view message = error_storage_failed ? storage_failure : std::string_view{last_error};
#else
    std::string_view message = last_error.message();
#endif
    if (message.size() > UINT32_MAX) {
        message = storage_failure;
    }
    if (dst != nullptr && cap > 0) {
        const auto count = std::min<std::size_t>(message.size(), cap - 1u);
        if (count > 0) {
            std::copy_n(message.begin(), count, dst);
        }
        dst[count] = '\0';
    }
    return static_cast<uint32_t>(message.size());
}
