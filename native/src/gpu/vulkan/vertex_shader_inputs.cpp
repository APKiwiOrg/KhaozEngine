#include "vertex_shader_inputs.hpp"
#include "gpu/abi.hpp"

#include <algorithm>
#include <limits>
#include <map>
#include <optional>
#include <utility>

namespace khaoz::vulkan {
namespace {

using words = std::span<const uint32_t>;
using decoration_key = std::pair<uint32_t, uint32_t>;
constexpr auto variable_decoration = std::numeric_limits<uint32_t>::max();
constexpr uint32_t vertex_model = 0;
constexpr uint32_t input_storage = 1;

enum class opcode : uint8_t {
    entry_point = 15,
    type_int = 21,
    type_float = 22,
    type_vector = 23,
    type_matrix = 24,
    type_array = 28,
    type_struct = 30,
    type_pointer = 32,
    constant = 43,
    spec_constant = 50,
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

struct decorations {
    std::optional<uint32_t> location;
    bool builtin{};
};

[[noreturn]] void malformed_interface() {
    gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
                "The SPIR-V vertex input interface is malformed");
}

void require_spirv(bool valid) {
    if (!valid)
        malformed_interface();
}

class vertex_interface {
  public:
    vertex_interface(std::string_view entry, uint32_t max_locations) : entry_(entry), max_locations_(max_locations) {}

    std::vector<vertex_shader_input> reflect(words module);

  private:
    void index(instruction command);
    void entry_point(words args);
    void decorate(decoration_key key, words args);
    void apply_groups();
    decorations decoration(decoration_key key) const;
    instruction definition(uint32_t id) const;
    void reflect_variable(uint32_t id);
    uint64_t expand(uint32_t type, std::optional<uint64_t> location, uint32_t depth);
    uint64_t structure(words members, uint32_t type, std::optional<uint64_t> location, uint32_t depth);

    std::string_view entry_;
    uint32_t max_locations_;
    std::optional<words> interface_;
    std::map<uint32_t, instruction> definitions_;
    std::map<decoration_key, decorations> decorations_;
    std::vector<instruction> groups_;
    std::vector<vertex_shader_input> inputs_;
};

void vertex_interface::entry_point(words args) {
    require_spirv(args.size() >= 3);
    if (args[0] != vertex_model)
        return;
    size_t matched{};
    for (size_t index = 2; index < args.size(); ++index) {
        for (unsigned shift = 0; shift < 32; shift += 8) {
            const auto letter = (args[index] >> shift) & 0xffu;
            if (letter == 0) {
                if (matched == entry_.size())
                    interface_ = args.subspan(index + 1);
                return;
            }
            if (matched == entry_.size() || letter != static_cast<unsigned char>(entry_[matched]))
                return;
            ++matched;
        }
    }
    malformed_interface();
}

void vertex_interface::decorate(decoration_key key, words args) {
    require_spirv(!args.empty());
    constexpr uint32_t builtin = 11;
    constexpr uint32_t location = 30;
    if (args[0] == builtin)
        decorations_[key].builtin = true;
    if (args[0] == location) {
        require_spirv(args.size() >= 2);
        decorations_[key].location = args[1];
    }
}

void vertex_interface::index(instruction command) {
    const auto args = command.operands;
    switch (command.operation) {
    case opcode::entry_point:
        entry_point(args);
        break;
    case opcode::decorate:
        require_spirv(args.size() >= 2);
        decorate({args[0], variable_decoration}, args.subspan(1));
        break;
    case opcode::member_decorate:
        require_spirv(args.size() >= 3);
        decorate({args[0], args[1]}, args.subspan(2));
        break;
    case opcode::group_decorate:
    case opcode::group_member_decorate:
        groups_.push_back(command);
        break;
    case opcode::type_int:
    case opcode::type_float:
    case opcode::type_vector:
    case opcode::type_matrix:
    case opcode::type_array:
    case opcode::type_struct:
    case opcode::type_pointer:
        require_spirv(!args.empty());
        definitions_.emplace(args[0], command);
        break;
    case opcode::constant:
    case opcode::spec_constant:
    case opcode::variable:
        require_spirv(args.size() >= 2);
        definitions_.emplace(args[1], command);
        break;
    default:
        break;
    }
}

decorations vertex_interface::decoration(decoration_key key) const {
    const auto value = decorations_.find(key);
    return value == decorations_.end() ? decorations{} : value->second;
}

void vertex_interface::apply_groups() {
    for (const auto& group : groups_) {
        const auto args = group.operands;
        const bool members = group.operation == opcode::group_member_decorate;
        require_spirv(!args.empty() && (!members || args.size() % 2 == 1));
        const auto source = decoration({args[0], variable_decoration});
        if (!source.builtin && !source.location)
            continue;
        for (size_t index = 1; index < args.size();) {
            const auto target = args[index++];
            const auto member = members ? args[index++] : variable_decoration;
            auto& result = decorations_[{target, member}];
            if (source.location)
                result.location = source.location;
            result.builtin |= source.builtin;
        }
    }
}

instruction vertex_interface::definition(uint32_t id) const {
    const auto value = definitions_.find(id);
    if (value == definitions_.end())
        malformed_interface();
    return value->second;
}

void vertex_interface::reflect_variable(uint32_t id) {
    const auto variable = definitions_.find(id);
    if (variable == definitions_.end() || variable->second.operation != opcode::variable)
        return;
    const auto args = variable->second.operands;
    require_spirv(args.size() >= 3);
    if (args[2] != input_storage)
        return;
    const auto value = decoration({id, variable_decoration});
    if (value.builtin)
        return;
    const auto pointer = definition(args[0]);
    require_spirv(pointer.operation == opcode::type_pointer && pointer.operands.size() >= 3);
    expand(pointer.operands[2], value.location, 0);
}

uint64_t vertex_interface::structure(words members, uint32_t type, std::optional<uint64_t> location, uint32_t depth) {
    uint64_t next = location.value_or(0);
    for (uint32_t index = 0; index < members.size(); ++index) {
        const auto field = decoration({type, index});
        if (field.builtin)
            continue;
        next = expand(members[index],
                      location ? std::optional<uint64_t>{next} : std::optional<uint64_t>{field.location}, depth + 1);
        if (location && next > max_locations_)
            break;
    }
    return next;
}

uint64_t vertex_interface::expand(uint32_t type, std::optional<uint64_t> location, uint32_t depth) {
    require_spirv(depth < 256);
    const auto value = definition(type);
    const auto args = value.operands;
    if (value.operation == opcode::type_struct)
        return structure(args.subspan(1), type, location, depth);
    if (!location)
        malformed_interface();
    if (value.operation == opcode::type_matrix || value.operation == opcode::type_array) {
        require_spirv(args.size() >= 3);
        uint32_t count = args[2];
        if (value.operation == opcode::type_array) {
            const auto length = definition(args[2]);
            require_spirv(length.operands.size() >= 3 &&
                          (length.operation == opcode::constant || length.operation == opcode::spec_constant));
            count = length.operands[2];
        }
        require_spirv(count != 0);
        auto next_location = *location;
        for (uint32_t index = 0; index < count; ++index) {
            const auto next = expand(args[1], next_location, depth + 1);
            if (next == next_location || next_location >= max_locations_)
                return next;
            next_location = next;
        }
        return next_location;
    }

    if (value.operation == opcode::type_vector)
        require_spirv(args.size() >= 3);
    const auto scalar = value.operation == opcode::type_vector ? definition(args[1]) : value;
    require_spirv(scalar.operands.size() >= 2);
    vertex_numeric_class numeric{};
    switch (scalar.operation) {
    case opcode::type_float:
        numeric = vertex_numeric_class::floating;
        break;
    case opcode::type_int:
        require_spirv(scalar.operands.size() >= 3);
        numeric =
            scalar.operands[2] == 0 ? vertex_numeric_class::unsigned_integer : vertex_numeric_class::signed_integer;
        break;
    default:
        malformed_interface();
    }
    if (scalar.operands[1] == 64)
        numeric = vertex_numeric_class::wide;
    inputs_.push_back({static_cast<uint32_t>(std::min(*location, uint64_t{variable_decoration})), numeric});
    return *location + 1;
}

std::vector<vertex_shader_input> vertex_interface::reflect(words module) {
    constexpr uint32_t spirv_magic = 0x07230203;
    require_spirv(module.size() >= 5 && module[0] == spirv_magic);
    for (auto remaining = module.subspan(5); !remaining.empty();) {
        const auto count = remaining[0] >> 16u;
        require_spirv(count > 0 && count <= remaining.size());
        const auto operation = remaining[0] & 0xffffu;
        if (operation <= std::numeric_limits<uint8_t>::max())
            index({static_cast<opcode>(operation), remaining.subspan(1, count - 1)});
        remaining = remaining.subspan(count);
    }
    if (!interface_)
        malformed_interface();
    const auto selected = *interface_;
    apply_groups();
    for (const auto id : selected)
        reflect_variable(id);
    std::ranges::sort(inputs_, {}, &vertex_shader_input::location);
    return std::move(inputs_);
}

} // namespace

std::vector<vertex_shader_input> reflect_vertex_inputs(std::span<const uint32_t> module, std::string_view entry_point,
                                                       uint32_t max_locations) {
    return vertex_interface{entry_point, max_locations}.reflect(module);
}

} // namespace khaoz::vulkan
