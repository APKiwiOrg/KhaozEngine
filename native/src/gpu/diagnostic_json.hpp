#pragma once

#include "gpu/query_contract.hpp"

#include <array>
#include <charconv>
#include <exception>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::gpu {

struct pipeline_witness {
    std::string json;
    uint32_t compiler_flags_bytes{};
};

enum class witness_flag_encoding : uint8_t { literal, json_escaped };

pipeline_witness read_pipeline_witness(const khaoz_gpu_pipeline_witness_desc& witness,
                                       witness_flag_encoding encoding = witness_flag_encoding::literal);
bool diagnostic_utf8(std::string_view text) noexcept;

struct diagnostic_read_failure final : std::exception {
    explicit diagnostic_read_failure(khaoz_gpu_diagnostic_reason cause) : reason(cause) {}
    const char* what() const noexcept override { return "Pipeline diagnostic evidence was unavailable"; }
    const khaoz_gpu_diagnostic_reason reason;
};

class diagnostic_json {
  public:
    explicit diagnostic_json(uint32_t capacity) : capacity_(capacity) { bytes_.reserve(capacity); }
    void append(std::string_view value);
    void quote(std::string_view value);
    size_t size() const noexcept { return bytes_.size(); }
    size_t available() const noexcept { return capacity_ - bytes_.size(); }
    void rewind(size_t checkpoint) { bytes_.resize(checkpoint); }
    void reserve_suffix(size_t length) noexcept { suffix_ = length; }
    template <class T> void number(T value) {
        std::array<char, 64> chars{};
        const auto result = std::to_chars(chars.data(), chars.data() + chars.size(), value);
        if (result.ec != std::errc{})
            throw diagnostic_read_failure{KHAOZ_GPU_DIAGNOSTIC_QUERY_FAILED};
        append({chars.data(), result.ptr});
    }
    std::vector<uint8_t> take() { return std::move(bytes_); }

  private:
    size_t capacity_;
    size_t suffix_{};
    std::vector<uint8_t> bytes_;
};

} // namespace khaoz::gpu
