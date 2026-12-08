#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <numbers>

#include "khaoz/khaoz_worldmath.h"
#include <doctest/doctest.h>

namespace {

template <typename Bits> struct UnaryBits {
    Bits input;
    Bits expected;
};

template <typename Bits> struct BinaryBits {
    Bits left;
    Bits right;
    Bits expected;
};

template <typename Float, typename Bits, std::size_t Count>
void check_bits(Float (*function)(Float), const UnaryBits<Bits> (&cases)[Count]) {
    static_assert(Count >= 20);
    for (const auto& row : cases) {
        CAPTURE(row.input);
        CHECK(std::bit_cast<Bits>(function(std::bit_cast<Float>(row.input))) == row.expected);
    }
}

template <typename Float, typename Bits, std::size_t Count>
void check_bits(Float (*function)(Float, Float), const BinaryBits<Bits> (&cases)[Count]) {
    static_assert(Count >= 20);
    for (const auto& row : cases) {
        CAPTURE(row.left);
        CAPTURE(row.right);
        CHECK(std::bit_cast<Bits>(function(std::bit_cast<Float>(row.left), std::bit_cast<Float>(row.right))) ==
              row.expected);
    }
}

// MPFR supplies the rounded bits for CORE-MATH .wc inputs and independently found binary32 near-midpoints.
constexpr UnaryBits<std::uint32_t> expf_cases[]{
    {0x3ed3d2a2u, 0x3fc1973fu}, {0xc18d4ca0u, 0x32b75bbcu}, {0xb460007du, 0x3f7ffffcu}, {0x34400100u, 0x3f800002u},
    {0x3dd893f6u, 0x3f8e471bu}, {0xc286e760u, 0x0ece2387u}, {0x42233509u, 0x5ce90ec4u}, {0xb9ee79e2u, 0x3f7fe232u},
    {0xb6ff0037u, 0x3f7fff81u}, {0xc14faa39u, 0x361ae5f4u}, {0xb6f5002fu, 0x3f7fff86u}, {0xb7b34082u, 0x3f7ffe99u},
    {0x36edffa3u, 0x3f80003bu}, {0xbbdaaa1cu, 0x3f7e4c20u}, {0xb99c99fdu, 0x3f7fec6du}, {0x39896365u, 0x3f800897u},
    {0xb9facb5bu, 0x3f7fe0a8u}, {0x3e113d77u, 0x3f938171u}, {0xb9a2da7au, 0x3f7feba5u}, {0xc1a3e323u, 0x30ae4225u},
};

constexpr UnaryBits<std::uint32_t> sinf_cases[]{
    {0xd14825d4u, 0xbf747419u}, {0x56be0315u, 0x3f6c3063u}, {0x699ae9bbu, 0xbf691218u}, {0x5d7e5345u, 0xbf6033f3u},
    {0x71a17690u, 0x3f7e27aeu}, {0xfdabd365u, 0x3db5f3c8u}, {0x6f4adb5du, 0xbe100731u}, {0x69dbf5b8u, 0x3f7b3b0eu},
    {0x3a1286e1u, 0x3a1286e0u}, {0x767dab5bu, 0xbf7ddbeau}, {0x64d0b455u, 0xbf536f4cu}, {0xda54fdbau, 0x3e01c9e8u},
    {0xd5b85c6au, 0x3e1335dfu}, {0xc984a4f3u, 0xbf66115bu}, {0x49b2acbdu, 0xbf5e1519u}, {0xf294c9bdu, 0xbf681edbu},
    {0xe727cc22u, 0x3e8bf948u}, {0xe28d0922u, 0xbf4b4f75u}, {0x4690f0f3u, 0xbf7adb1fu}, {0x3f6e747cu, 0x3f4d704du},
};

constexpr UnaryBits<std::uint32_t> cosf_cases[]{
    {0x493c94d7u, 0x3f792cdeu}, {0x462cb2d5u, 0x3f556c42u}, {0x40f7b662u, 0x3de6ddeeu}, {0x7f325a53u, 0xbf73eec3u},
    {0x5d2b81a4u, 0xbeffa0bdu}, {0xed4d0115u, 0xbf146b05u}, {0x4a0dd2b0u, 0x3f3ceb54u}, {0x6fc3110au, 0xbf181de5u},
    {0xd8254114u, 0xbf30b6a4u}, {0xcf342b74u, 0x3f635150u}, {0xca35aee0u, 0x3f3d5370u}, {0x3bdd8efdu, 0x3f7ffe80u},
    {0xf687e739u, 0x3f44442fu}, {0xce23927fu, 0xbf330cadu}, {0xfed6820bu, 0x3f26b3e3u}, {0xc5b65050u, 0xbf7eaeadu},
    {0xc8a12b5fu, 0x3f6c494eu}, {0xdfd42701u, 0x3f2fda6eu}, {0x4dcc3d49u, 0xbe87d962u}, {0xc718ce65u, 0x3f40ef86u},
};

constexpr UnaryBits<std::uint32_t> acosf_cases[]{
    {0x3e2329f4u, 0x3fb49443u}, {0x3bd706bdu, 0x3fc838d3u}, {0x3684888eu, 0x3fc90fb9u}, {0xbf3cd3b3u, 0x40199ebcu},
    {0xb46eee07u, 0x3fc90fdcu}, {0x3dae4ce7u, 0x3fbe27acu}, {0xb46ef1b6u, 0x3fc90fddu}, {0xb3ddd975u, 0x3fc90fdbu},
    {0x366910e1u, 0x3fc90fbeu}, {0xb9f2edddu, 0x3fc91f09u}, {0xb46ef230u, 0x3fc90fddu}, {0x32889f6cu, 0x3fc90fdau},
    {0xb46ef2a2u, 0x3fc90fddu}, {0x3e311f8cu, 0x3fb2cf42u}, {0x3f6ebac1u, 0x3ebd248bu}, {0xb3dde70au, 0x3fc90fdcu},
    {0x385c9115u, 0x3fc90e21u}, {0x35d222a4u, 0x3fc90fcdu}, {0x32885ae3u, 0x3fc90fdbu}, {0x3288b0f5u, 0x3fc90fdau},
};

constexpr BinaryBits<std::uint32_t> powf_cases[]{
    {0xcf980000u, 0x4b000001u, 0xff800000u}, {0x7bd63180u, 0x3f800cf1u, 0x7bdd643bu},
    {0x303b3eb9u, 0x3f801404u, 0x3038d8acu}, {0x52053a80u, 0x3f801566u, 0x52077b6eu},
    {0x23efc19fu, 0x3f806572u, 0x23d505adu}, {0x2a3ed60bu, 0x3f81114eu, 0x2a155439u},
    {0x041748bcu, 0x3f8118bcu, 0x03957733u}, {0x2df23f29u, 0x3f811bf7u, 0x2dc43894u},
    {0x668b8b76u, 0x3f815505u, 0x66f52b50u}, {0x73231bd4u, 0x3f815579u, 0x73ac0cf1u},
    {0x68826c87u, 0x3f815ec8u, 0x68efb684u}, {0x79e39df0u, 0x3f818877u, 0x7a9618d6u},
    {0x0f93a9b9u, 0x3f818d71u, 0x0f03fd77u}, {0x329074ecu, 0x3f818f83u, 0x326843beu},
    {0x18853f05u, 0x3f81e528u, 0x17ef832bu}, {0x05463928u, 0x3f81e966u, 0x046db281u},
    {0x3348d6deu, 0x3f81e9f1u, 0x331c0b8eu}, {0x0e420218u, 0x3f821b85u, 0x0d7c7250u},
    {0x40634126u, 0x3f822facu, 0x40683a05u}, {0x4438e690u, 0x3f8265cbu, 0x445141aau},
};

constexpr UnaryBits<std::uint32_t> log2f_cases[]{
    {0x4c8d866au, 0x41d128c9u}, {0x3edef3b8u, 0xbf998648u}, {0x4a56dc10u, 0x41adfa5fu}, {0x0dca44ccu, 0xc2c6ae03u},
    {0x7935e754u, 0x42e7039au}, {0x1a0a5b19u, 0xc295c688u}, {0x0a6f6e76u, 0xc2d4316cu}, {0x5c146b00u, 0x4264daa5u},
    {0x270cc0deu, 0xc24373afu}, {0x4c63033bu, 0x41ce9cf0u}, {0x14b63cdcu, 0xc2aafb0cu}, {0x7f5dc12bu, 0x42ff95ecu},
    {0x06a5dbafu, 0xc2e3409cu}, {0x7deef6f8u, 0x42f9cd22u}, {0x6108af75u, 0x4286307fu}, {0x3ee0fe79u, 0xbf97d746u},
    {0x60caa5d3u, 0x4285535fu}, {0x1fcfd883u, 0xc27d33d9u}, {0x44f16101u, 0x412ea47au}, {0x490b10ceu, 0x4198f4fcu},
};

constexpr UnaryBits<std::uint64_t> exp_cases[]{
    {0xc0874910d52d3052ull, 0x0000000000000000ull}, {0xc0874910d52d3051ull, 0x0000000000000001ull},
    {0xc0874910d52d3050ull, 0x0000000000000001ull}, {0x3ca0000000000000ull, 0x3ff0000000000001ull},
    {0x3ca0000000000001ull, 0x3ff0000000000001ull}, {0x3ca0000000000002ull, 0x3ff0000000000001ull},
    {0x3ca0000000000003ull, 0x3ff0000000000001ull}, {0x3ca0000000000004ull, 0x3ff0000000000001ull},
    {0x3ca0000000000005ull, 0x3ff0000000000001ull}, {0x3ca0000000000006ull, 0x3ff0000000000001ull},
    {0x3ca0000000000007ull, 0x3ff0000000000001ull}, {0x3ca0000000000008ull, 0x3ff0000000000001ull},
    {0x3ca0000000000009ull, 0x3ff0000000000001ull}, {0x3ca000000000000aull, 0x3ff0000000000001ull},
    {0x3ca000000000000bull, 0x3ff0000000000001ull}, {0x3ca000000000000cull, 0x3ff0000000000001ull},
    {0x3ca000000000000dull, 0x3ff0000000000001ull}, {0x3ca000000000000eull, 0x3ff0000000000001ull},
    {0x3ca000000000000full, 0x3ff0000000000001ull}, {0x3ca0000000000010ull, 0x3ff0000000000001ull},
};

constexpr UnaryBits<std::uint64_t> sin_cases[]{
    {0x400005023d32fee5ull, 0x3fed109ad145c88full}, {0x3f200874a5f9fc33ull, 0x3f200874a54e4265ull},
    {0x3f7009ee184a02e7ull, 0x3f7009eb68a55928ull}, {0x3f400aeab577dc9aull, 0x3f400aeaaab74d9eull},
    {0x3f600e730f98fd44ull, 0x3f600e72631e50c1ull}, {0x3f800f620e3203b4ull, 0x3f800f5744a7cb3aull},
    {0x3fc0102947e7003bull, 0x3fc0056056c44c8bull}, {0x3fb013b76f655be4ull, 0x3fb01102ffcdb46bull},
    {0x3f1015b4fa4d915bull, 0x3f1015b4fa22381cull}, {0x3ff0192deafac33full, 0x3feb0868a9061ed0ull},
    {0x3fb01a1c30445418ull, 0x3fb01764856366baull}, {0x3fb01a9891dd8e91ull, 0x3fb017e0a8039fb5ull},
    {0x3f40202c01ab4668ull, 0x3f40202bf6bfc204ull}, {0x3f00274e0d9c490bull, 0x3f00274e0d914f03ull},
    {0x3fa0285070f9f1bcull, 0x3fa027a0b1c18c61ull}, {0x3f602a31aed55ef6ull, 0x3f602a30fed68bc7ull},
    {0x3f202a936ee9e7cfull, 0x3f202a936e39dc80ull}, {0x3ff034c2318b3f2dull, 0x3feb25c49fd302caull},
    {0x3fc03749c462134eull, 0x3fc02c314e24a08cull}, {0x3f4038f3177e2192ull, 0x3f4038f30c5ff972ull},
};

constexpr UnaryBits<std::uint64_t> cos_cases[]{
    {0x3f30009effd4bedaull, 0x3fefffffeffec1fcull}, {0x3ff00147eec5cfa5ull, 0x3fe148001d3ec044ull},
    {0x3f80066bbcf2cf68ull, 0x3fefffbfccad4182ull}, {0x3fd00786b0bf4210ull, 0x3fef006612beb9a8ull},
    {0x3f800a33764a0a83ull, 0x3fefffbfae5fd5b9ull}, {0x3f500c82b482ed92ull, 0x3feffffefe6f0e46ull},
    {0x3f900fd9e73df0d7ull, 0x3feffefe05227acbull}, {0x3e800ff807f60deeull, 0x3fefffffffffffbfull},
    {0x3eb012b5104d296eull, 0x3fefffffffffefdbull}, {0x3fd0155dcbae56fdull, 0x3feefeae4553975aull},
    {0x3f7018eea667029bull, 0x3fefffefcdfd370full}, {0x3f001d2bb8888ac0ull, 0x3fefffffffbf15cdull},
    {0x3fe0203b71ba100full, 0x3fec05a5d60be0ffull}, {0x3f80240a42cca393ull, 0x3fefffbede7f48e4ull},
    {0x3f60255d06667798ull, 0x3feffffbed3bc2d5ull}, {0x3f20281750d15454ull, 0x3feffffffbebdb3aull},
    {0x3f202eea46ed8ed8ull, 0x3feffffffbe86879ull}, {0x3fa0309272a36a6dull, 0x3feffbe7a84689beull},
    {0x3f60309d23227c1cull, 0x3feffffbe78c9795ull}, {0x3ee033627ce2fa85ull, 0x3feffffffffbe626ull},
};

constexpr UnaryBits<std::uint64_t> acos_cases[]{
    {0x3fedffff776c7505ull, 0x3fd6bf3ba258567bull}, {0x3fe022efc1ed056dull, 0x3ff0ad1f27f8943full},
    {0x3fe064abf8e63253ull, 0x3ff086f4ccb61e07ull}, {0x3fc08e9c87f4b0a6ull, 0x3ff70eaaa4ebae50ull},
    {0x3fd08f067eee444dull, 0x3ff4f207e5ca56a4ull}, {0x3f90ac3566d3857cull, 0x3ff8df49bd86b2abull},
    {0x3fe0bf1aef3b811eull, 0x3ff05219e289818full}, {0x3fe0e5dc0380efd6ull, 0x3ff03b5290412f07ull},
    {0x3fe11b3c109f983bull, 0x3ff01bd20609b7b3ull}, {0x3fc182be1fd47c31ull, 0x3ff6efe0514da12aull},
    {0x3fd18ad9c9ee503cull, 0x3ff4b0b6877bd439ull}, {0x3fc1d85e1704d11dull, 0x3ff6e511cf494e05ull},
    {0x3fb246d2ca0e55f4ull, 0x3ff7fd4e6a04bcb0ull}, {0x3fe297c587bf1e61ull, 0x3fee6d01f178bb48ull},
    {0x3fe2d1c0b731db15ull, 0x3fee258b48a46a99ull}, {0x3fd307b45ef23cd1ull, 0x3ff44d5ac555971bull},
    {0x3fd3109569949702ull, 0x3ff44b0789ae170bull}, {0x3fc321c97e3ee0e9ull, 0x3ff6bb749e6be71eull},
    {0x3fd337b43d2813a6ull, 0x3ff440c7bb9855b8ull}, {0x3fe348a4d5aadaaaull, 0x3fed91908656a36aull},
};

constexpr BinaryBits<std::uint64_t> pow_cases[]{
    {0x431c4269c893fd34ull, 0x3fd4000000000000ull, 0x40ed79ca618b9632ull},
    {0x3feae37ed1670326ull, 0x3fef967df66a2020ull, 0x3feaf2f1054bc4b4ull},
    {0x3fe619e4bd9e9323ull, 0x3fd4d31ec6d44040ull, 0x3fec5e8c40cb428aull},
    {0x3fe585e1192393deull, 0x3fc274cefe288080ull, 0x3fee38a93eb53e1eull},
    {0x3fe90ba84474f3e3ull, 0x3fe7bc68394a2020ull, 0x3feaae8331ce5c8cull},
    {0x3fe726cd8f8aa920ull, 0x3fdf921e84d44040ull, 0x3feb47185aa1cf90ull},
    {0x3fe1d06cac4007f7ull, 0x3fb2999bb0510100ull, 0x3feeaaae1482004full},
    {0x3fe5ac6d6dc2a1b2ull, 0x3fde467e38d44040ull, 0x3fea9d065f15fab6ull},
    {0x3fe173c78d5350f6ull, 0x3fc744e257a88080ull, 0x3feca91c3b072087ull},
    {0x3fe82f6e211cdeb8ull, 0x3fee1b5feb4a2020ull, 0x3fe896d698c35e54ull},
    {0x3fef2ff9248c5e3full, 0x3fc7b78423a88080ull, 0x3fefd90cd8ad61e6ull},
    {0x3fe76ad5c9292b65ull, 0x3fe0fa8c76aa2020ull, 0x3feb1d38d8ced6d1ull},
    {0x3fe00929fb6649caull, 0x3fea87174451417eull, 0x3fe20c0425b8fa06ull},
    {0x3fe022b42ddd8b2bull, 0x3fec4e3e8c46f468ull, 0x3fe1767bf0f6aed2ull},
    {0x3fe0fbcd29b56829ull, 0x3fe57347b643eac2ull, 0x3fe4ed9af3ea18c3ull},
    {0x3fe30b3e414e3d3bull, 0x3fea6c0a38da8066ull, 0x3fe4d8d99ac41402ull},
    {0x3fef915022fdc3d1ull, 0x3fe379635d68a0ebull, 0x3fefbc75d05f1554ull},
    {0x3fe036373ebd3793ull, 0x3fe646a333e529aaull, 0x3fe3eed5a524d844ull},
    {0x3febc8e6305f2420ull, 0x3fe48fdcde36faeaull, 0x3fed393b5ad11fd6ull},
    {0x3fe46dd033e098e0ull, 0x3fe9eeaf4fee9a37ull, 0x3fe63e5460d03661ull},
};

constexpr UnaryBits<std::uint64_t> log2_cases[]{
    {0x000012ff40373cbbull, 0xc0901702598b4b68ull}, {0x000025fe806e7976ull, 0xc0901302598b4b68ull},
    {0x3ff90564eb47015dull, 0x3fe4a46d4bb4f1b7ull}, {0x3ff9068e631d1d55ull, 0x3fe4a6921a4cc769ull},
    {0x3ff9091e8671fb08ull, 0x3fe4ab4c471ac03cull}, {0x3ff93561f8f8520cull, 0x3fe4fca3e48908deull},
    {0x3ff93746345b32ebull, 0x3fe5001a929a377aull}, {0x3ff93f3d3b772055ull, 0x3fe50ead665ccdd2ull},
    {0x3ff94e2e20dff37eull, 0x3fe529f7761cd34eull}, {0x3ff94eca515a4dc1ull, 0x3fe52b1464e9fea3ull},
    {0x3ff95137f5c26db9ull, 0x3fe52f822d306638ull}, {0x3ff964225e50ff39ull, 0x3fe551f37d43899aull},
    {0x3ff9657fb49b5e92ull, 0x3fe5546e968a6edfull}, {0x3ff966bc712b909eull, 0x3fe556ae4db28916ull},
    {0x3ff970dd9eedabedull, 0x3fe56913ac490507ull}, {0x3ff9726b92246660ull, 0x3fe56be5b9dd5963ull},
    {0x3ff97a59c2fe0257ull, 0x3fe57a46b0319155ull}, {0x3ff990020f39bbe9ull, 0x3fe5a1745cecad15ull},
    {0x3ff98f38d8df645bull, 0x3fe5a008f3042907ull}, {0x3ff9930c72b4d48full, 0x3fe5a6f1d0d3d2b8ull},
};

template <typename T> void check_positive_zero(T value) {
    CHECK(value == T{0});
    CHECK_FALSE(std::signbit(value));
}

template <typename T> void check_negative_zero(T value) {
    CHECK(value == T{0});
    CHECK(std::signbit(value));
}

template <typename T> struct special_value_functions {
    T (*exp)(T);
    T (*sin)(T);
    T (*cos)(T);
    T (*acos)(T);
    T (*pow)(T, T);
    T (*log2)(T);
};

template <typename T> void check_special_values(const special_value_functions<T>& functions) {
    const T inf = std::numeric_limits<T>::infinity();
    const T nan = std::numeric_limits<T>::quiet_NaN();
    const T plus_zero{0};
    const T minus_zero = -T{0};

    CHECK(std::isnan(functions.exp(nan)));
    CHECK(functions.exp(plus_zero) == T{1});
    CHECK(functions.exp(minus_zero) == T{1});
    CHECK(functions.exp(inf) == inf);
    check_positive_zero(functions.exp(-inf));

    CHECK(std::isnan(functions.sin(nan)));
    check_positive_zero(functions.sin(plus_zero));
    check_negative_zero(functions.sin(minus_zero));
    CHECK(std::isnan(functions.sin(inf)));
    CHECK(std::isnan(functions.sin(-inf)));

    CHECK(std::isnan(functions.cos(nan)));
    CHECK(functions.cos(plus_zero) == T{1});
    CHECK(functions.cos(minus_zero) == T{1});
    CHECK(std::isnan(functions.cos(inf)));
    CHECK(std::isnan(functions.cos(-inf)));

    CHECK(std::isnan(functions.acos(nan)));
    CHECK(functions.acos(plus_zero) == std::numbers::pi_v<T> / T{2});
    CHECK(functions.acos(minus_zero) == std::numbers::pi_v<T> / T{2});
    CHECK(std::isnan(functions.acos(inf)));
    CHECK(std::isnan(functions.acos(-inf)));
    check_positive_zero(functions.acos(T{1}));

    CHECK(std::isnan(functions.pow(nan, T{2})));
    CHECK(std::isnan(functions.pow(T{2}, nan)));
    CHECK(functions.pow(nan, plus_zero) == T{1});
    CHECK(functions.pow(T{1}, nan) == T{1});
    check_positive_zero(functions.pow(plus_zero, T{3}));
    check_negative_zero(functions.pow(minus_zero, T{3}));
    check_positive_zero(functions.pow(minus_zero, T{2}));
    CHECK(functions.pow(minus_zero, -T{3}) == -inf);
    CHECK(functions.pow(inf, T{3}) == inf);
    CHECK(functions.pow(-inf, T{3}) == -inf);
    CHECK(functions.pow(T{2}, inf) == inf);
    check_positive_zero(functions.pow(T{2}, -inf));
    CHECK(std::isnan(functions.pow(-T{2}, T{0.5})));

    CHECK(std::isnan(functions.log2(nan)));
    CHECK(functions.log2(plus_zero) == -inf);
    CHECK(functions.log2(minus_zero) == -inf);
    CHECK(functions.log2(inf) == inf);
    CHECK(std::isnan(functions.log2(-inf)));
    CHECK(std::isnan(functions.log2(-T{1})));
    check_positive_zero(functions.log2(T{1}));
}

template <typename Bits> struct TrigBits {
    Bits input;
    Bits sine;
    Bits cosine;
};

template <typename Float> struct trig_pair {
    Float (*sin)(Float);
    Float (*cos)(Float);
};

constexpr TrigBits<std::uint32_t> huge_float_trig[]{
    {0x4b800000u, 0xbf47917cu, 0x3f2056b4u},
    {0x7b800000u, 0x3ec171a3u, 0xbf6d0668u},
};
constexpr TrigBits<std::uint64_t> huge_double_trig[]{
    {0x7e70000000000000ull, 0xbfc460b8ae1c886eull, 0x3fef9785160c8815ull},
};

template <typename Float, typename Bits> void check_trig(const trig_pair<Float>& functions, const TrigBits<Bits>& row) {
    CAPTURE(row.input);
    const Float value = std::bit_cast<Float>(row.input);
    CHECK(std::bit_cast<Bits>(functions.sin(value)) == row.sine);
    CHECK(std::bit_cast<Bits>(functions.cos(value)) == row.cosine);
}

} // namespace

TEST_SUITE("math") {

    TEST_CASE("SpecialValuesFollowIeee") {
        check_special_values(special_value_functions<float>{khaoz_worldmath_expf, khaoz_worldmath_sinf,
                                                            khaoz_worldmath_cosf, khaoz_worldmath_acosf,
                                                            khaoz_worldmath_powf, khaoz_worldmath_log2f});
        check_special_values(special_value_functions<double>{khaoz_worldmath_exp, khaoz_worldmath_sin,
                                                             khaoz_worldmath_cos, khaoz_worldmath_acos,
                                                             khaoz_worldmath_pow, khaoz_worldmath_log2});
    }

    TEST_CASE("HardCasesRoundCorrectly") {
        check_bits(khaoz_worldmath_expf, expf_cases);
        check_bits(khaoz_worldmath_sinf, sinf_cases);
        check_bits(khaoz_worldmath_cosf, cosf_cases);
        check_bits(khaoz_worldmath_acosf, acosf_cases);
        check_bits(khaoz_worldmath_powf, powf_cases);
        check_bits(khaoz_worldmath_log2f, log2f_cases);
        check_bits(khaoz_worldmath_exp, exp_cases);
        check_bits(khaoz_worldmath_sin, sin_cases);
        check_bits(khaoz_worldmath_cos, cos_cases);
        check_bits(khaoz_worldmath_acos, acos_cases);
        check_bits(khaoz_worldmath_pow, pow_cases);
        check_bits(khaoz_worldmath_log2, log2_cases);
    }

    TEST_CASE("HugeTrigArgumentsReduceCorrectly") {
        check_trig(trig_pair<float>{khaoz_worldmath_sinf, khaoz_worldmath_cosf}, huge_float_trig[0]);
        check_trig(trig_pair<float>{khaoz_worldmath_sinf, khaoz_worldmath_cosf}, huge_float_trig[1]);
        check_trig(trig_pair<double>{khaoz_worldmath_sin, khaoz_worldmath_cos}, huge_double_trig[0]);
    }
}
