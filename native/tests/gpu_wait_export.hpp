#pragma once

#ifdef _WIN32
#define KHAOZ_GPU_WAIT_EXPORT extern "C" __declspec(dllexport)
#else
#define KHAOZ_GPU_WAIT_EXPORT extern "C" __attribute__((visibility("default")))
#endif
