#ifndef KHAOZ_WORLDMATH_H
#define KHAOZ_WORLDMATH_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

/// Rounds binary32 to nearest with default FP controls. Preserves controls and may raise IEEE status flags.
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_expf(float value);
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_sinf(float value);
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_cosf(float value);
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_acosf(float value);
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_powf(float value, float exponent);
KHAOZ_API float KHAOZ_CALL khaoz_worldmath_log2f(float value);

/// Rounds binary64 to nearest with default FP controls. Preserves controls and may raise IEEE status flags.
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_exp(double value);
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_sin(double value);
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_cos(double value);
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_acos(double value);
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_pow(double value, double exponent);
KHAOZ_API double KHAOZ_CALL khaoz_worldmath_log2(double value);

#ifdef __cplusplus
}
#endif

#endif
