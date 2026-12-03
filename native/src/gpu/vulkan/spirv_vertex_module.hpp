#pragma once

#include <cstdint>
#include <map>
#include <span>

namespace khaoz::vulkan::spirv {

using words = std::span<const uint32_t>;

enum class opcode : uint8_t {
    undef = 1,
    entry_point = 15,
    type_bool = 20,
    type_int = 21,
    type_float = 22,
    type_vector = 23,
    type_matrix = 24,
    type_array = 28,
    type_struct = 30,
    type_pointer = 32,
    constant_true = 41,
    constant_false = 42,
    constant = 43,
    constant_composite = 44,
    constant_null = 46,
    spec_constant_true = 48,
    spec_constant_false = 49,
    spec_constant = 50,
    spec_constant_composite = 51,
    spec_constant_op = 52,
    variable = 59,
    decorate = 71,
    member_decorate = 72,
    group_decorate = 74,
    group_member_decorate = 75,
};

struct instruction {
    opcode operation;
    words operands;
};

using definitions = std::map<uint32_t, instruction>;

[[noreturn]] void malformed_interface();
void require_spirv(bool valid);
instruction definition(const definitions& module, uint32_t id);

} // namespace khaoz::vulkan::spirv
