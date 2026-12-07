#pragma once

#include "khaoz/khaoz_shapes.h"

#include <Jolt/Jolt.h>
#include <Jolt/Physics/StateRecorder.h>

#include <algorithm>
#include <bit>
#include <concepts>
#include <cstring>
#include <exception>
#include <limits>
#include <memory_resource>
#include <span>
#include <stdexcept>
#include <vector>

namespace khaoz::physics {

inline uint64_t checkpoint_checksum(std::span<const uint8_t> payload) {
    uint64_t result = 14695981039346656037ull;
    for (const auto byte : payload)
        result = (result ^ byte) * 1099511628211ull;
    return result;
}

struct InvalidCheckpoint final : std::exception {};

struct CheckpointSaveFailure final : std::exception {
    explicit CheckpointSaveFailure(khaoz_status status) noexcept : status(status) {}

    khaoz_status status;
};

class CheckpointWriter {
  public:
    template <class... Fields> void operator()(const Fields&... fields) { (put(fields), ...); }

    void append(std::span<const uint8_t> bytes) { bytes_.insert(bytes_.end(), bytes.begin(), bytes.end()); }

    void count(size_t size) {
        if (size > UINT32_MAX)
            throw std::length_error("Checkpoint record count exceeds its wire width.");
        put(uint32_t(size));
    }

    void blob(std::span<const uint8_t> bytes) {
        count(bytes.size());
        append(bytes);
    }

    std::span<const uint8_t> bytes() const { return bytes_; }

  private:
    template <std::unsigned_integral T> void put(T value) {
        for (size_t shift = 0; shift < sizeof(T) * 8; shift += 8)
            bytes_.push_back(uint8_t(uint64_t(value) >> shift));
    }

    void put(double value) { put(std::bit_cast<uint64_t>(value)); }
    void put(float value) { put(std::bit_cast<uint32_t>(value)); }
    void put(khaoz_vec3 value) { (*this)(value.x, value.y, value.z); }
    void put(khaoz_quat value) { (*this)(value.x, value.y, value.z, value.w); }
    void put(khaoz_pose value) { (*this)(value.position, value.orientation); }

    std::vector<uint8_t> bytes_;
};

class CheckpointReader {
  public:
    explicit CheckpointReader(std::span<const uint8_t> input) : remaining_(input) {}

    template <class... Fields> void operator()(Fields&... fields) { (get(fields), ...); }

    std::span<const uint8_t> take(size_t size) {
        if (size > remaining_.size())
            throw InvalidCheckpoint{};
        const auto bytes = remaining_.first(size);
        remaining_ = remaining_.subspan(size);
        return bytes;
    }

    uint32_t count(size_t minimum_record_size, size_t limit = UINT32_MAX) {
        uint32_t size;
        get(size);
        if (size > limit || size > remaining_.size() / minimum_record_size)
            throw InvalidCheckpoint{};
        return size;
    }

    std::span<const uint8_t> blob() { return take(count(1)); }
    bool empty() const { return remaining_.empty(); }

  private:
    template <std::unsigned_integral T> void get(T& value) {
        const auto bytes = take(sizeof(T));
        uint64_t bits = 0;
        for (size_t index = 0; index < bytes.size(); ++index)
            bits |= uint64_t(bytes[index]) << (8 * index);
        value = T(bits);
    }

    void get(double& value) {
        uint64_t bits;
        get(bits);
        value = std::bit_cast<double>(bits);
    }

    void get(float& value) {
        uint32_t bits;
        get(bits);
        value = std::bit_cast<float>(bits);
    }

    void get(khaoz_vec3& value) { (*this)(value.x, value.y, value.z); }
    void get(khaoz_quat& value) { (*this)(value.x, value.y, value.z, value.w); }
    void get(khaoz_pose& value) { (*this)(value.position, value.orientation); }

    std::span<const uint8_t> remaining_;
};

class CheckpointRecorder final : public JPH::StateRecorder {
  public:
    CheckpointRecorder() = default;
    explicit CheckpointRecorder(std::span<const uint8_t> input) : remaining_(input) {}

    void WriteBytes(const void* data, size_t size) noexcept override {
        if (write_status_ != KHAOZ_OK || size == 0)
            return;
        try {
            const auto* first = static_cast<const uint8_t*>(data);
            output_.insert(output_.end(), first, first + size);
        } catch (const std::bad_alloc&) {
            write_status_ = KHAOZ_ERROR_OUT_OF_MEMORY;
        } catch (...) {
            write_status_ = KHAOZ_ERROR_INTERNAL;
        }
    }

    void ReadBytes(void* data, size_t size) override {
        if (size > remaining_.size()) {
            failed_ = true;
            std::memset(data, 0, size);
            return;
        }
        std::memcpy(data, remaining_.data(), size);
        remaining_ = remaining_.subspan(size);
    }

    // Jolt's object loader expects EOF only after a read beyond the end.
    bool IsEOF() const override { return failed_; }
    bool IsFailed() const override { return failed_ || write_status_ != KHAOZ_OK; }
    bool consumed() const { return remaining_.empty() && !IsFailed(); }
    std::span<const uint8_t> bytes() const {
        if (write_status_ != KHAOZ_OK)
            throw CheckpointSaveFailure{write_status_};
        return output_;
    }

  private:
    std::pmr::vector<uint8_t> output_;
    khaoz_status write_status_ = KHAOZ_OK;
    std::span<const uint8_t> remaining_;
    bool failed_ = false;
};

} // namespace khaoz::physics
