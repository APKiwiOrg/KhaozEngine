#include "portable_math.hpp"
#include "khaoz/khaoz_worldmath.h"

extern "C" {
float cr_expf(float value);
float cr_sinf(float value);
float cr_cosf(float value);
float cr_acosf(float value);
float cr_powf(float value, float exponent);
float cr_log2f(float value);
double cr_exp(double value);
double cr_sin(double value);
double cr_cos(double value);
double cr_acos(double value);
double cr_pow(double value, double exponent);
double cr_log2(double value);
}

float khaoz::worlddata::math::expf(float value) noexcept {
    return cr_expf(value);
}

float KHAOZ_CALL khaoz_worldmath_expf(float value) {
    return khaoz::worlddata::math::expf(value);
}

float khaoz::worlddata::math::sinf(float value) noexcept {
    return cr_sinf(value);
}

float KHAOZ_CALL khaoz_worldmath_sinf(float value) {
    return khaoz::worlddata::math::sinf(value);
}

float khaoz::worlddata::math::cosf(float value) noexcept {
    return cr_cosf(value);
}

float KHAOZ_CALL khaoz_worldmath_cosf(float value) {
    return khaoz::worlddata::math::cosf(value);
}

float khaoz::worlddata::math::acosf(float value) noexcept {
    return cr_acosf(value);
}

float KHAOZ_CALL khaoz_worldmath_acosf(float value) {
    return khaoz::worlddata::math::acosf(value);
}

float khaoz::worlddata::math::powf(float value, float exponent) noexcept {
    return cr_powf(value, exponent);
}

float KHAOZ_CALL khaoz_worldmath_powf(float value, float exponent) {
    return khaoz::worlddata::math::powf(value, exponent);
}

float khaoz::worlddata::math::log2f(float value) noexcept {
    return cr_log2f(value);
}

float KHAOZ_CALL khaoz_worldmath_log2f(float value) {
    return khaoz::worlddata::math::log2f(value);
}

double khaoz::worlddata::math::exp(double value) noexcept {
    return cr_exp(value);
}

double KHAOZ_CALL khaoz_worldmath_exp(double value) {
    return khaoz::worlddata::math::exp(value);
}

double khaoz::worlddata::math::sin(double value) noexcept {
    return cr_sin(value);
}

double KHAOZ_CALL khaoz_worldmath_sin(double value) {
    return khaoz::worlddata::math::sin(value);
}

double khaoz::worlddata::math::cos(double value) noexcept {
    return cr_cos(value);
}

double KHAOZ_CALL khaoz_worldmath_cos(double value) {
    return khaoz::worlddata::math::cos(value);
}

double khaoz::worlddata::math::acos(double value) noexcept {
    return cr_acos(value);
}

double KHAOZ_CALL khaoz_worldmath_acos(double value) {
    return khaoz::worlddata::math::acos(value);
}

double khaoz::worlddata::math::pow(double value, double exponent) noexcept {
    return cr_pow(value, exponent);
}

double KHAOZ_CALL khaoz_worldmath_pow(double value, double exponent) {
    return khaoz::worlddata::math::pow(value, exponent);
}

double khaoz::worlddata::math::log2(double value) noexcept {
    return cr_log2(value);
}

double KHAOZ_CALL khaoz_worldmath_log2(double value) {
    return khaoz::worlddata::math::log2(value);
}
