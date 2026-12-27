#include "limits.hpp"
#include "read_context.hpp"

#include <array>
#include <charconv>
#include <cstdint>
#include <string_view>
#include <system_error>

namespace khaoz::render::gltf {
namespace {

std::vector<node_index> nodes_of(json_node entry, std::string_view name, const read_context& context, subject at) {
    std::vector<node_index> result;
    if (const auto list = member(entry, name)) {
        for_each_entry(*list, at, [&](std::uint32_t, json_node value) {
            result.push_back(to_index<node_index>(value, context.sizes.nodes, at));
        });
    }
    return result;
}

template <std::size_t Size>
std::optional<std::array<float, Size>> floats_of(json_node entry, std::string_view name, const read_context& context,
                                                 subject at) {
    const auto value = member(entry, name);
    if (!value)
        return std::nullopt;
    std::array<float, Size> result{};
    context.numbers.to_floats(*value, result, at);
    return result;
}

node_row read_node(json_node entry, const read_context& context, subject at) {
    node_row row;
    row.name = label_of(entry, "name", at);
    (void)optional_index<table_index<gltf_table::cameras>>(entry, "camera", context.sizes.cameras, at);
    row.matrix = floats_of<16>(entry, "matrix", context, at);
    row.translation = floats_of<3>(entry, "translation", context, at);
    row.rotation = floats_of<4>(entry, "rotation", context, at);
    row.scale = floats_of<3>(entry, "scale", context, at);
    row.children = nodes_of(entry, "children", context, at);
    row.mesh = optional_index<mesh_index>(entry, "mesh", context.sizes.meshes, at);
    row.skin = optional_index<skin_index>(entry, "skin", context.sizes.skins, at);
    if (const auto weights = member(entry, "weights")) {
        for_each_entry(*weights, at, [&](std::uint32_t, json_node value) {
            row.weights.push_back(context.numbers.to_narrowed(value, at));
        });
    }
    return row;
}

skin_row read_skin(json_node entry, const read_context& context, subject at) {
    skin_row row;
    row.name = label_of(entry, "name", at);
    row.joints = nodes_of(entry, "joints", context, at);
    row.inverse_binds = optional_index<accessor_index>(entry, "inverseBindMatrices", context.sizes.accessors, at);
    (void)optional_index<node_index>(entry, "skeleton", context.sizes.nodes, at);
    return row;
}

// Matched without case, as the loader of today parses these names.
template <std::size_t Size>
std::size_t name_of(json_node value, const std::array<std::string_view, Size>& names, subject at) {
    const std::string_view text = to_text(value, at);
    for (std::size_t index = 0; index < Size; ++index) {
        const std::string_view name = names[index];
        bool same = name.size() == text.size();
        for (std::size_t c = 0; same && c < text.size(); ++c) {
            const char lowered = text[c] >= 'A' && text[c] <= 'Z' ? static_cast<char>(text[c] - 'A' + 'a') : text[c];
            same = lowered == name[c];
        }
        if (same)
            return index;
    }
    refuse(refusal_reason::json_unknown_value, at);
}

animation_sampler_row read_animation_sampler(json_node entry, const read_context& context, subject at) {
    constexpr std::array<std::string_view, 3> modes{"linear", "step", "cubicspline"};
    const std::size_t accessors = context.sizes.accessors;
    animation_sampler_row row{index_or_first<accessor_index>(entry, "input", accessors, at),
                              index_or_first<accessor_index>(entry, "output", accessors, at)};
    if (const auto mode = member(entry, "interpolation"))
        row.mode = static_cast<interpolation>(name_of(*mode, modes, at));
    return row;
}

// int.Parse: white space, one sign and digits, then white space and after that null characters.
std::optional<std::int32_t> parse_as_managed(std::string_view text) {
    constexpr std::string_view whitespace = " \t\r\n\v\f";
    text = text.substr(0, text.find_last_not_of('\0') + 1);
    const auto start = text.find_first_not_of(whitespace);
    if (start == std::string_view::npos)
        return std::nullopt;
    text = text.substr(start, text.find_last_not_of(whitespace) - start + 1);
    if (text.starts_with('+')) {
        text.remove_prefix(1);
        if (text.starts_with('-'))
            return std::nullopt;
    }
    std::int32_t value = 0;
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    if (error != std::errc{} || end != text.data() + text.size())
        return std::nullopt;
    return value;
}

void resolve_pointer(channel_row& channel, json_node target, std::size_t nodes, subject at) {
    const auto extensions = member(target, "extensions");
    if (!extensions)
        return;
    const auto pointer_extension = member(*extensions, "KHR_animation_pointer");
    if (!pointer_extension)
        return;
    const auto text = member(*pointer_extension, "pointer");
    if (!text || text->kind() == value_kind::null)
        return;
    auto pointer = to_text(*text, at);
    constexpr std::string_view prefix = "/nodes/";
    if (!pointer.starts_with(prefix))
        return;
    pointer.remove_prefix(prefix.size());

    const auto slash = pointer.find('/');
    const auto index = parse_as_managed(pointer.substr(0, slash));
    if (!index)
        return;
    if (!channel.node && *index >= 0) {
        const auto named = static_cast<std::uint32_t>(*index);
        if (named < nodes)
            channel.node = node_index::check(named, nodes, at);
        else
            channel.missing_node = named;
    }
    if (slash == std::string_view::npos)
        return;

    const auto property = pointer.substr(slash + 1);
    constexpr std::array<std::string_view, 4> names{"translation", "rotation", "scale", "weights"};
    for (std::size_t i = 0; i < names.size(); ++i)
        if (property == names[i])
            channel.property = static_cast<animated_property>(i);
}

channel_row read_channel(json_node entry, std::uint32_t samplers, const read_context& context, subject at) {
    constexpr std::array<std::string_view, 5> paths{"translation", "rotation", "scale", "weights", "pointer"};
    channel_row row;
    const auto sampler = member(entry, "sampler");
    row.sampler = sampler ? to_u32(*sampler, at) : 0;
    if (row.sampler >= samplers)
        refuse(refusal_reason::index_out_of_range, at, row.sampler, samplers);
    const json_node target = required_member(entry, "target", value_kind::object, at);
    require_object(target, at);
    row.node = optional_index<node_index>(target, "node", context.sizes.nodes, at);
    row.property =
        static_cast<animated_property>(name_of(required_member(target, "path", value_kind::string, at), paths, at));
    if (row.property == animated_property::pointer)
        resolve_pointer(row, target, context.sizes.nodes, at);
    return row;
}

animation_row read_animation(json_node entry, read_context& context, subject at) {
    document_tables& tables = context.document.tables;
    animation_row row;
    row.name = label_of(entry, "name", at);
    row.first_sampler = static_cast<std::uint32_t>(tables.animation_samplers.size());
    if (const auto samplers = member(entry, "samplers")) {
        for_each_entry(*samplers, at, [&](std::uint32_t, json_node sampler) {
            const auto next = static_cast<std::uint32_t>(tables.animation_samplers.size());
            require_within(limits::table_entries, std::uint64_t{next} + 1, {gltf_table::animation_samplers, next});
            require_object(sampler, at);
            tables.animation_samplers.push_back(read_animation_sampler(sampler, context, at));
            ++row.sampler_count;
        });
    }
    if (const auto channels = member(entry, "channels")) {
        for_each_entry(*channels, at, [&](std::uint32_t, json_node channel) {
            require_object(channel, at);
            row.channels.push_back(read_channel(channel, row.sampler_count, context, at));
        });
    }
    return row;
}

} // namespace

void read_scene(json_node root, read_context& context) {
    document_tables& tables = context.document.tables;
    for_each_row(root, "nodes", gltf_table::nodes,
                 [&](json_node entry, subject at) { tables.nodes.push_back(read_node(entry, context, at)); });
    for_each_row(root, "scenes", gltf_table::scenes, [&](json_node entry, subject at) {
        tables.scenes.push_back({nodes_of(entry, "nodes", context, at)});
    });
    if (const auto scene = member(root, "scene")) {
        const subject at{gltf_table::scenes, 0};
        tables.default_scene = to_index<table_index<gltf_table::scenes>>(*scene, context.sizes.scenes, at).get();
    }
    for_each_row(root, "skins", gltf_table::skins,
                 [&](json_node entry, subject at) { tables.skins.push_back(read_skin(entry, context, at)); });
    for_each_row(root, "animations", gltf_table::animations,
                 [&](json_node entry, subject at) { tables.animations.push_back(read_animation(entry, context, at)); });
    for_each_row(root, "cameras", gltf_table::cameras, [](json_node, subject) {});
}

} // namespace khaoz::render::gltf
