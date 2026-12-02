#include "spirv_vertex_specialization.hpp"
#include "gpu/abi.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <limits>
#include <vector>

namespace khaoz::vulkan::spirv {

[[noreturn]] void malformed_interface() {
    gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                "The SPIR-V vertex input interface is malformed");
}

void require_spirv(bool valid) {
    if (!valid)
        malformed_interface();
}

instruction definition(const definitions& module, uint32_t id) {
    const auto value = module.find(id);
    if (value == module.end())
        malformed_interface();
    return value->second;
}

namespace {

enum class spec_opcode : uint8_t {
    u_convert = 113,
    s_convert = 114,
    s_negate = 126,
    i_add = 128,
    i_sub = 130,
    i_mul = 132,
    u_div = 134,
    s_div = 135,
    u_mod = 137,
    s_rem = 138,
    s_mod = 139,
    logical_equal = 164,
    logical_not_equal = 165,
    logical_or = 166,
    logical_and = 167,
    logical_not = 168,
    select = 169,
    i_equal = 170,
    i_not_equal = 171,
    u_greater = 172,
    s_greater = 173,
    u_greater_equal = 174,
    s_greater_equal = 175,
    u_less = 176,
    s_less = 177,
    u_less_equal = 178,
    s_less_equal = 179,
    shift_right_logical = 194,
    shift_right_arithmetic = 195,
    shift_left_logical = 196,
    bitwise_or = 197,
    bitwise_xor = 198,
    bitwise_and = 199,
    bitwise_not = 200,
};

[[noreturn]] void unsupported_specialization(uint32_t operation) {
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_VERTEX_SPEC_CONSTANT_UNSUPPORTED);
    details.invalid_value = operation;
    throw gpu::refusal_error{KHAOZ_ERROR_UNSUPPORTED, details,
                             "The SPIR-V vertex input array uses an unsupported specialization operation or type"};
}

size_t operand_count(uint32_t operation) {
    if (operation > std::numeric_limits<uint8_t>::max())
        unsupported_specialization(operation);
    switch (static_cast<spec_opcode>(operation)) {
    case spec_opcode::u_convert:
    case spec_opcode::s_convert:
    case spec_opcode::s_negate:
    case spec_opcode::logical_not:
    case spec_opcode::bitwise_not:
        return 1;
    case spec_opcode::select:
        return 3;
    case spec_opcode::i_add:
    case spec_opcode::i_sub:
    case spec_opcode::i_mul:
    case spec_opcode::u_div:
    case spec_opcode::s_div:
    case spec_opcode::u_mod:
    case spec_opcode::s_rem:
    case spec_opcode::s_mod:
    case spec_opcode::logical_equal:
    case spec_opcode::logical_not_equal:
    case spec_opcode::logical_or:
    case spec_opcode::logical_and:
    case spec_opcode::i_equal:
    case spec_opcode::i_not_equal:
    case spec_opcode::u_greater:
    case spec_opcode::s_greater:
    case spec_opcode::u_greater_equal:
    case spec_opcode::s_greater_equal:
    case spec_opcode::u_less:
    case spec_opcode::s_less:
    case spec_opcode::u_less_equal:
    case spec_opcode::s_less_equal:
    case spec_opcode::shift_right_logical:
    case spec_opcode::shift_right_arithmetic:
    case spec_opcode::shift_left_logical:
    case spec_opcode::bitwise_or:
    case spec_opcode::bitwise_xor:
    case spec_opcode::bitwise_and:
        return 2;
    }
    unsupported_specialization(operation);
}

uint64_t mask(uint32_t width) { return std::numeric_limits<uint64_t>::max() >> (64u - width); }

bool negative(scalar_default value) { return (value.bits & (uint64_t{1} << (value.width - 1u))) != 0; }

uint64_t sign_extend(scalar_default value) { return negative(value) ? value.bits | ~mask(value.width) : value.bits; }

int64_t signed_value(scalar_default value) { return std::bit_cast<int64_t>(sign_extend(value)); }

uint64_t signed_division(spec_opcode operation, const std::array<scalar_default, 3>& args) {
    const auto dividend = signed_value(args[0]);
    const auto divisor = signed_value(args[1]);
    require_spirv(divisor != 0);
    const auto minimum = uint64_t{1} << (args[0].width - 1u);
    // SPIR-V leaves SDiv, SRem and SMod undefined for the signed minimum over minus one.
    require_spirv(args[0].bits != minimum || divisor != -1);
    if (operation == spec_opcode::s_div)
        return static_cast<uint64_t>(dividend / divisor);
    const auto remainder = dividend % divisor;
    if (operation == spec_opcode::s_mod && remainder != 0 && (remainder < 0) != (divisor < 0))
        return static_cast<uint64_t>(remainder + divisor);
    return static_cast<uint64_t>(remainder);
}

uint64_t shift(spec_opcode operation, const std::array<scalar_default, 3>& args) {
    const auto first = args[0];
    const auto amount = args[1].bits;
    require_spirv(amount < first.width);
    if (operation == spec_opcode::shift_left_logical)
        return first.bits << amount;
    if (operation == spec_opcode::shift_right_arithmetic && amount != 0 && negative(first))
        return (sign_extend(first) >> amount) | (std::numeric_limits<uint64_t>::max() << (64u - amount));
    return first.bits >> amount;
}

uint64_t apply_operation(spec_opcode operation, const std::array<scalar_default, 3>& args) {
    const auto first = args[0].bits;
    const auto second = args[1].bits;
    switch (operation) {
    case spec_opcode::u_convert:
        return first;
    case spec_opcode::s_convert:
        return sign_extend(args[0]);
    case spec_opcode::s_negate:
        return uint64_t{0} - first;
    case spec_opcode::i_add:
        return first + second;
    case spec_opcode::i_sub:
        return first - second;
    case spec_opcode::i_mul:
        return first * second;
    case spec_opcode::u_div:
        require_spirv(second != 0);
        return first / second;
    case spec_opcode::u_mod:
        require_spirv(second != 0);
        return first % second;
    case spec_opcode::s_div:
    case spec_opcode::s_rem:
    case spec_opcode::s_mod:
        return signed_division(operation, args);
    case spec_opcode::shift_left_logical:
    case spec_opcode::shift_right_logical:
    case spec_opcode::shift_right_arithmetic:
        return shift(operation, args);
    case spec_opcode::bitwise_or:
        return first | second;
    case spec_opcode::bitwise_xor:
        return first ^ second;
    case spec_opcode::bitwise_and:
        return first & second;
    case spec_opcode::bitwise_not:
        return ~first;
    case spec_opcode::logical_not:
        return first == 0;
    case spec_opcode::logical_or:
        return first != 0 || second != 0;
    case spec_opcode::logical_and:
        return first != 0 && second != 0;
    case spec_opcode::logical_equal:
    case spec_opcode::i_equal:
        return first == second;
    case spec_opcode::logical_not_equal:
    case spec_opcode::i_not_equal:
        return first != second;
    case spec_opcode::select:
        return first != 0 ? second : args[2].bits;
    case spec_opcode::u_greater:
        return first > second;
    case spec_opcode::u_greater_equal:
        return first >= second;
    case spec_opcode::u_less:
        return first < second;
    case spec_opcode::u_less_equal:
        return first <= second;
    case spec_opcode::s_greater:
        return signed_value(args[0]) > signed_value(args[1]);
    case spec_opcode::s_greater_equal:
        return signed_value(args[0]) >= signed_value(args[1]);
    case spec_opcode::s_less:
        return signed_value(args[0]) < signed_value(args[1]);
    case spec_opcode::s_less_equal:
        return signed_value(args[0]) <= signed_value(args[1]);
    }
    malformed_interface();
}

} // namespace

uint32_t specialization_defaults::scalar_width(instruction type, uint32_t operation) const {
    if (type.operation == opcode::type_bool)
        return 1;
    if (type.operation != opcode::type_int)
        unsupported_specialization(operation);
    require_spirv(type.operands.size() >= 3 && type.operands[1] != 0);
    if (type.operands[1] > 64)
        unsupported_specialization(operation);
    return type.operands[1];
}

scalar_default specialization_defaults::literal(instruction value) const {
    require_spirv(value.operands.size() >= 2);
    const auto width = scalar_width(definition(module_, value.operands[0]), static_cast<uint32_t>(value.operation));
    switch (value.operation) {
    case opcode::constant_true:
    case opcode::spec_constant_true:
        return {1, width};
    case opcode::constant_false:
    case opcode::spec_constant_false:
    case opcode::constant_null:
        return {0, width};
    case opcode::constant:
    case opcode::spec_constant: {
        require_spirv(value.operands.size() == (width <= 32 ? 3u : 4u));
        uint64_t bits = value.operands[2];
        if (width > 32)
            bits |= uint64_t{value.operands[3]} << 32u;
        return {bits & mask(width), width};
    }
    default:
        unsupported_specialization(static_cast<uint32_t>(value.operation));
    }
}

scalar_default specialization_defaults::evaluate(uint32_t id) {
    if (const auto cached = values_.find(id); cached != values_.end())
        return cached->second;

    std::vector<uint32_t> pending{id};
    while (!pending.empty()) {
        const auto current = pending.back();
        const auto value = definition(module_, current);
        if (value.operation != opcode::spec_constant_op) {
            values_.emplace(current, literal(value));
            pending.pop_back();
            continue;
        }
        require_spirv(value.operands.size() >= 3);
        const auto operation = value.operands[2];
        const auto count = operand_count(operation);
        const auto operands = value.operands.subspan(3);
        require_spirv(operands.size() == count);
        const auto missing =
            std::ranges::find_if(operands, [&](uint32_t operand) { return !values_.contains(operand); });
        if (missing != operands.end()) {
            require_spirv(definition(module_, *missing).operands.data() < value.operands.data());
            pending.push_back(*missing);
            continue;
        }

        std::array<scalar_default, 3> args{};
        std::ranges::transform(operands, args.begin(), [&](uint32_t operand) { return values_.at(operand); });
        const auto width = scalar_width(definition(module_, value.operands[0]), operation);
        const auto bits = apply_operation(static_cast<spec_opcode>(operation), args);
        values_.emplace(current, scalar_default{bits & mask(width), width});
        pending.pop_back();
    }
    return values_.at(id);
}

uint64_t specialization_defaults::array_length(uint32_t id) {
    const auto value = definition(module_, id);
    require_spirv(value.operands.size() >= 2);
    const auto type = definition(module_, value.operands[0]);
    require_spirv(type.operation == opcode::type_int && type.operands.size() >= 3);
    const auto result = evaluate(id);
    require_spirv(result.bits != 0 && (type.operands[2] == 0 || !negative(result)));
    return result.bits;
}

} // namespace khaoz::vulkan::spirv
