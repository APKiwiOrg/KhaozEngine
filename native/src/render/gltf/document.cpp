#include "document.hpp"

#include "checked.hpp"
#include "common/fp_scope.hpp"
#include "glb.hpp"
#include "json_tree_checks.hpp"
#include "limits.hpp"
#include "read_context.hpp"
#include "uri.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>
#include <utility>

namespace khaoz::render::gltf {
namespace {

constexpr subject json_root{gltf_table::json, 0};

std::vector<std::string_view> names_of(json_node root, std::string_view name) {
    std::vector<std::string_view> result;
    if (const auto list = member(root, name)) {
        for_each_entry(*list, json_root, [&](std::uint32_t, json_node value) {
            const std::string_view text = to_text(value, json_root);
            require_within(limits::string_bytes, text.size(), json_root);
            result.push_back(text);
        });
    }
    return result;
}

// Digits and dots as System.Version reads them: two to four numbers, the first of them 2 or more.
void check_asset(json_node root) {
    const json_node asset = required_member(root, "asset", value_kind::object, json_root);
    require_object(asset, json_root);
    const std::string_view version =
        to_text(required_member(asset, "version", value_kind::string, json_root), json_root);
    std::size_t parts = 1;
    std::size_t digits = 0;
    std::uint64_t major = 0;
    bool valid = true;
    for (const char here : version) {
        if (here == '.') {
            valid = valid && digits != 0;
            ++parts;
            digits = 0;
        } else if (here >= '0' && here <= '9' && digits < 9) {
            if (parts == 1)
                major = major * 10 + static_cast<std::uint64_t>(here - '0');
            ++digits;
        } else {
            valid = false;
        }
    }
    if (!valid || digits == 0 || parts < 2 || parts > 4 || major < 2)
        refuse(refusal_reason::asset_version_unsupported, json_root, major, 2);
}

std::size_t size_of_table(json_node root, std::string_view name, gltf_table table) {
    const auto list = member(root, name);
    if (!list)
        return 0;
    const subject at{table, 0};
    if (list->kind() != value_kind::array)
        refuse(refusal_reason::json_wrong_type, at, static_cast<std::uint64_t>(list->kind()),
               static_cast<std::uint64_t>(value_kind::array));
    require_within(limits::table_entries, list->size(), at);
    return list->size();
}

table_sizes sizes_of(json_node root) {
    table_sizes sizes;
    sizes.buffers = size_of_table(root, "buffers", gltf_table::buffers);
    sizes.views = size_of_table(root, "bufferViews", gltf_table::buffer_views);
    sizes.accessors = size_of_table(root, "accessors", gltf_table::accessors);
    sizes.images = size_of_table(root, "images", gltf_table::images);
    sizes.textures = size_of_table(root, "textures", gltf_table::textures);
    sizes.samplers = size_of_table(root, "samplers", gltf_table::samplers);
    sizes.materials = size_of_table(root, "materials", gltf_table::materials);
    sizes.meshes = size_of_table(root, "meshes", gltf_table::meshes);
    sizes.nodes = size_of_table(root, "nodes", gltf_table::nodes);
    sizes.skins = size_of_table(root, "skins", gltf_table::skins);
    sizes.animations = size_of_table(root, "animations", gltf_table::animations);
    sizes.scenes = size_of_table(root, "scenes", gltf_table::scenes);
    sizes.cameras = size_of_table(root, "cameras", gltf_table::cameras);
    return sizes;
}

void read_root(json_node root, const khaoz::fp::FpScope& fp, file_access access, opened_document& document,
               work_count& work) {
    require_object(root, json_root);
    if (root.document_has_invalid_text())
        refuse(refusal_reason::json_invalid_text, json_root);
    std::vector<std::string_view> used = names_of(root, "extensionsUsed");
    std::sort(used.begin(), used.end());
    check_tree(root, used, work);
    check_asset(root);
    std::uint32_t position = 0;
    for (const std::string_view required : names_of(root, "extensionsRequired")) {
        if (!known_extension(required))
            refuse(refusal_reason::required_extension_unknown, json_root, position);
        document.tables.quantized = document.tables.quantized || required == "KHR_mesh_quantization";
        document.tables.required_dds = document.tables.required_dds || required == "MSFT_texture_dds";
        document.tables.required_webp = document.tables.required_webp || required == "EXT_texture_webp";
        document.tables.required_ktx2 = document.tables.required_ktx2 || required == "KHR_texture_basisu";
        ++position;
    }
    read_context context{number_reader{fp}, sizes_of(root), access, document};
    read_buffers_and_accessors(root, context);
    read_meshes(root, context);
    read_surfaces(root, context);
    read_scene(root, context);
}

// The bytes of every buffer, each cut to its declared length, after the sum of what stands behind them has passed.
std::vector<byte_view> buffer_bytes(const opened_document& opened, std::span<const std::span<const std::byte>> files) {
    std::vector<byte_view> result;
    result.reserve(opened.tables.buffers.size());
    checked total{0};
    bool chunk_counted = false;
    std::vector<bool> file_counted(files.size());
    for (std::uint32_t index = 0; index < opened.tables.buffers.size(); ++index) {
        const buffer_row& row = opened.tables.buffers[index];
        const subject at{gltf_table::buffers, index};
        byte_view content{row.source.data, at};
        bool counted = false;
        if (row.source.origin == byte_origin::external) {
            content = {files[row.source.request], at};
            counted = file_counted[row.source.request];
            file_counted[row.source.request] = true;
        } else if (row.source.origin == byte_origin::binary_chunk) {
            content = opened.binary.value_or(byte_view{}).about(at);
            counted = chunk_counted;
            chunk_counted = true;
        }
        if (!counted)
            total = total + content.size();
        require_within(limits::buffer_bytes, total.value(at), at);
        if (content.size() < row.length)
            refuse(refusal_reason::buffer_too_short, at, content.size(), row.length);
        result.push_back(content.slice(0, row.length));
    }
    return result;
}

} // namespace

void for_each_row(json_node root, std::string_view name, gltf_table table,
                  const std::function<void(json_node, subject)>& visit) {
    if (const auto list = member(root, name)) {
        for_each_entry(*list, {table, 0}, [&](std::uint32_t index, json_node entry) {
            const subject at{table, index};
            require_object(entry, at);
            visit(entry, at);
        });
    }
}

std::uint32_t u32_or(json_node object, std::string_view name, std::uint32_t fallback, subject at) {
    const auto value = member(object, name);
    return value ? to_u32(*value, at) : fallback;
}

std::string label_of(json_node object, std::string_view name, subject at) {
    const auto value = member(object, name);
    if (!value || value->kind() == value_kind::null)
        return {};
    return to_label(*value, at);
}

std::optional<std::string_view> uri_of(json_node object, subject at) {
    const auto value = member(object, "uri");
    if (!value || value->kind() == value_kind::null)
        return std::nullopt;
    return to_text(*value, at);
}

byte_source external_source(std::string_view uri, read_context& context, subject at) {
    relative_path path = path_of_uri(uri, at);
    if (context.access == file_access::none)
        refuse(refusal_reason::external_without_files, at);
    const auto [kept, added] = context.requested.try_emplace(path.path, context.document.requests.size());
    if (added)
        context.document.requests.push_back(
            {std::string(uri), std::move(path.path), path.levels_up, at.table, at.index});
    byte_source source;
    source.origin = byte_origin::external;
    source.request = kept->second;
    return source;
}

opened_document open_document(std::span<const std::byte> file, file_access access, work_count& work) {
    opened_document document;
    auto json = file;
    if (access == file_access::none || has_glb_magic(file)) {
        const glb parts = read_glb(file);
        json = parts.json.bytes();
        document.binary = parts.binary;
    } else {
        require_within(limits::json_bytes, json.size(), json_root);
    }
    std::string text;
    text.reserve(json.size());
    for (const std::byte value : json)
        text.push_back(static_cast<char>(value));
    const bool parsed = khaoz::worlddata::json::reader::read(
        text, [&](const khaoz::fp::FpScope& fp, json_node root) { read_root(root, fp, access, document, work); },
        {.strict = true, .max_depth = limits::json_depth.most});
    if (!parsed) {
        require_within(limits::json_depth, nesting_of(text), json_root);
        refuse(refusal_reason::json_invalid, json_root);
    }
    return document;
}

loaded_document load_document(opened_document&& opened, std::span<const std::span<const std::byte>> files,
                              work_count& work) {
    if (files.size() != opened.requests.size())
        throw std::invalid_argument("One span of bytes for each file the document asks for");
    checked external{0};
    for (std::size_t request = 0; request < files.size(); ++request) {
        const external_request& asked = opened.requests[request];
        const subject at{asked.table, asked.index};
        require_within(limits::file_bytes, files[request].size(), at);
        external = external + files[request].size();
        require_within(limits::external_bytes, external.value(at), at);
    }
    const std::vector<byte_view> buffers = buffer_bytes(opened, files);
    loaded_document result;
    {
        const fp::FpScope scope;
        result.content = check_content(opened.tables, buffers, work);
    }
    result.images.reserve(opened.tables.images.size());
    for (std::uint32_t index = 0; index < opened.tables.images.size(); ++index) {
        const image_row& image = opened.tables.images[index];
        const subject at{gltf_table::images, index};
        byte_view bytes{image.source.data, at};
        if (image.source.origin == byte_origin::external)
            bytes = {files[image.source.request], at};
        else if (image.source.origin == byte_origin::view && image.view)
            bytes = result.content.views[image.view->get()].bytes.about(at);
        result.images.push_back(bytes);
        result.content.images[index] = sniff_image(bytes.bytes());
    }
    result.tables = std::move(opened.tables);
    return result;
}

} // namespace khaoz::render::gltf
