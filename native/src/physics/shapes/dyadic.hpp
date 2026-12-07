#pragma once

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdint>
#include <vector>

namespace khaoz::physics {

// Signed base-2^32 words with a separate exponent, for exact finite binary32 feature predicates.
class Dyadic {
  public:
    Dyadic() = default;
    explicit Dyadic(float value) {
        const uint32_t bits = std::bit_cast<uint32_t>(value);
        const auto raw_exponent = int((bits >> 23u) & 255u);
        const uint32_t mantissa = (bits & 0x7fffffu) | (raw_exponent ? 0x800000u : 0u);
        if (mantissa == 0)
            return;
        const int power = std::max(raw_exponent, 1) - 150;
        exponent_ = int(std::floor(double(power) / 32));
        const auto shifted = uint64_t(mantissa) << unsigned(power - 32 * exponent_);
        words_.push_back(uint32_t(shifted));
        words_.push_back(uint32_t(shifted >> 32u));
        sign_ = (bits >> 31u) != 0 ? -1 : 1;
        normalize();
    }

    int sign() const { return sign_; }

    double approximate_quotient(const Dyadic& denominator) const {
        if (!sign_)
            return 0;
        const int scale = high_word_exponent() - denominator.high_word_exponent();
        return std::ldexp(leading_words() / denominator.leading_words(), 32 * scale);
    }

    float divided_by(const Dyadic& denominator) const { return float(approximate_quotient(denominator)); }

    friend Dyadic operator*(const Dyadic& a, const Dyadic& b) {
        Dyadic out;
        if (!a.sign_ || !b.sign_)
            return out;
        out.exponent_ = a.exponent_ + b.exponent_;
        out.sign_ = a.sign_ * b.sign_;
        out.words_.resize(a.words_.size() + b.words_.size());
        for (size_t i = 0; i < a.words_.size(); ++i) {
            uint64_t carry = 0;
            for (size_t j = 0; j < b.words_.size(); ++j) {
                const auto term = uint64_t(a.words_[i]) * b.words_[j] + out.words_[i + j] + carry;
                out.words_[i + j] = uint32_t(term);
                carry = term >> 32u;
            }
            out.words_[i + b.words_.size()] = uint32_t(carry);
        }
        out.normalize();
        return out;
    }

    friend Dyadic operator+(const Dyadic& a, const Dyadic& b) { return combine(a, b, 1); }
    friend Dyadic operator-(const Dyadic& a, const Dyadic& b) { return combine(a, b, -1); }

  private:
    int high_word_exponent() const { return exponent_ + int(words_.size()) - 1; }

    double leading_words() const {
        const size_t high = words_.size() - 1;
        const double tail = high == 0 ? 0.0 : std::ldexp(double(words_[high - 1]), -32);
        return sign_ * (words_[high] + tail);
    }

    uint32_t word(int index) const {
        const auto i = size_t(index - exponent_);
        return i < words_.size() ? words_[i] : 0u;
    }

    static Dyadic combine(const Dyadic& a, const Dyadic& b, int direction) {
        if (!b.sign_)
            return a;
        if (!a.sign_) {
            Dyadic out = b;
            out.sign_ *= direction;
            return out;
        }
        const int end = std::max(a.exponent_ + int(a.words_.size()), b.exponent_ + int(b.words_.size()));
        Dyadic out;
        out.exponent_ = std::min(a.exponent_, b.exponent_);
        int64_t carry = 0;
        for (int i = out.exponent_; i < end; ++i) {
            const int64_t sum = carry + int64_t(a.word(i)) * a.sign_ + int64_t(b.word(i)) * b.sign_ * direction;
            out.words_.push_back(uint32_t(sum));
            carry = (sum - int64_t(out.words_.back())) / 0x100000000LL;
        }
        out.sign_ = carry < 0 ? -1 : 1;
        out.words_.push_back(uint32_t(carry));
        if (out.sign_ < 0) {
            uint64_t one = 1;
            for (auto& word : out.words_) {
                one += 0xFFFFFFFFull - word;
                word = uint32_t(one);
                one >>= 32u;
            }
        }
        out.normalize();
        return out;
    }

    void normalize() {
        while (!words_.empty() && words_.back() == 0)
            words_.pop_back();
        if (words_.empty()) {
            sign_ = 0;
            return;
        }
        const auto first = std::find_if(words_.begin(), words_.end(), [](auto word) { return word != 0; });
        exponent_ += int(first - words_.begin());
        words_.erase(words_.begin(), first);
    }

    std::vector<uint32_t> words_;
    int exponent_ = 0;
    int sign_ = 0;
};

} // namespace khaoz::physics
