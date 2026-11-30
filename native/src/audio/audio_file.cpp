#include "audio_file.hpp"

#include <cerrno>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <string>
#else
#include <fcntl.h>
#include <unistd.h>
#endif

namespace khaoz::audio {

void AudioFile::Close::operator()(std::FILE* file) const noexcept { std::fclose(file); }

// Opened non-inheritable, because a child process started meanwhile would otherwise keep the asset open after close.
AudioFile::AudioFile(const char* path) {
#ifdef _WIN32
    const int size = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, nullptr, 0);
    if (size <= 0) {
        open_reason = KHAOZ_AUDIO_DECODE_IO_FAULT;
        return;
    }
    std::wstring wide(static_cast<size_t>(size), L'\0');
    if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, path, -1, wide.data(), size) == 0) {
        open_reason = KHAOZ_AUDIO_DECODE_IO_FAULT;
        return;
    }
    std::FILE* file = nullptr;
    const int error = _wfopen_s(&file, wide.c_str(), L"rbN");
#else
    std::FILE* file = nullptr;
    int error = 0;
    const int descriptor = ::open(path, O_RDONLY | O_CLOEXEC);
    if (descriptor < 0) {
        error = errno;
    } else {
        file = ::fdopen(descriptor, "rb");
        if (file == nullptr) {
            error = errno;
            ::close(descriptor);
        }
    }
#endif
    file_.reset(file);
    if (!file_) {
        open_reason =
            error == ENOENT || error == ENOTDIR ? KHAOZ_AUDIO_DECODE_MISSING_FILE : KHAOZ_AUDIO_DECODE_IO_FAULT;
    }
}

size_t AudioFile::read(void* destination, size_t size, size_t count) noexcept {
    const auto read = std::fread(destination, size, count, file_.get());
    fault_ = fault_ || std::ferror(file_.get()) != 0;
    return read;
}

bool AudioFile::seek(int64_t offset, SeekOrigin origin) noexcept {
#ifdef _WIN32
    const bool success = _fseeki64(file_.get(), offset, static_cast<int>(origin)) == 0;
#else
    const bool success = fseeko(file_.get(), offset, static_cast<int>(origin)) == 0;
#endif
    fault_ = fault_ || !success;
    return success;
}

int64_t AudioFile::tell() noexcept {
#ifdef _WIN32
    const auto position = _ftelli64(file_.get());
#else
    const auto position = ftello(file_.get());
#endif
    fault_ = fault_ || position < 0;
    return position;
}

} // namespace khaoz::audio
