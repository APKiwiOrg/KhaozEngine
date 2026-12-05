#ifndef KHAOZ_CORE_H
#define KHAOZ_CORE_H

#include <stdint.h>

#if defined(_WIN32)
#define KHAOZ_CALL __cdecl
#if defined(KHAOZ_NATIVE_FIXTURE_BUILD)
#define KHAOZ_API __declspec(dllexport)
#else
#define KHAOZ_API
#endif
#else
#define KHAOZ_CALL
#define KHAOZ_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_NATIVE_ABI_VERSION 17u

typedef int32_t khaoz_status;
enum khaoz_status_code {
    KHAOZ_OK = 0,
    KHAOZ_ERROR_INVALID_ARGUMENT = 1,
    KHAOZ_ERROR_STALE_HANDLE = 2,
    KHAOZ_ERROR_WRONG_KIND = 3,
    KHAOZ_ERROR_WRONG_OWNER = 4,
    KHAOZ_ERROR_UNSUPPORTED = 5,
    KHAOZ_ERROR_INSUFFICIENT_CAPACITY = 6,
    KHAOZ_ERROR_FAULTED = 7,
    KHAOZ_ERROR_OUT_OF_MEMORY = 8,
    KHAOZ_ERROR_INTERNAL = 9
};

KHAOZ_API uint32_t KHAOZ_CALL khaoz_native_abi_version(void);

/* Returns the thread's diagnostic length in bytes, excluding NUL. A writable buffer receives a terminated prefix. */
KHAOZ_API uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap);

#ifdef __cplusplus
}
#endif

#endif
