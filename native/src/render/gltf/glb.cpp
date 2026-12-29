#include "glb.hpp"

#include "limits.hpp"

#include <cstdint>

namespace khaoz::render::gltf {
namespace {

constexpr std::uint32_t glb_magic = 0x46546C67;
constexpr std::uint32_t json_chunk = 0x4E4F534A;
constexpr std::uint32_t binary_chunk = 0x004E4942;
constexpr std::uint64_t header_bytes = 12;
constexpr std::uint64_t chunk_head_bytes = 8;

void check_header(const byte_view& file) {
    const subject at;
    if (file.size() < header_bytes)
        refuse(refusal_reason::glb_header_truncated, at, file.size(), header_bytes);
    if (file.u32(0) != glb_magic)
        refuse(refusal_reason::glb_bad_magic, at, file.u32(0), glb_magic);
    if (file.u32(4) != 2)
        refuse(refusal_reason::glb_bad_version, at, file.u32(4), 2);
    const std::uint32_t declared = file.u32(8);
    if (declared > file.size())
        refuse(refusal_reason::glb_length_past_file, at, declared, file.size());
    if (declared < file.size())
        refuse(refusal_reason::glb_bytes_after_length, at, file.size(), declared);
}

} // namespace

bool has_glb_magic(std::span<const std::byte> bytes) {
    return bytes.size() >= sizeof(glb_magic) && byte_view{bytes, subject{}}.u32(0) == glb_magic;
}

glb read_glb(std::span<const std::byte> bytes) {
    require_within(limits::file_bytes, bytes.size(), subject{});
    const byte_view file{bytes, subject{}};
    check_header(file);
    glb result;
    std::uint64_t offset = header_bytes;
    std::uint32_t chunk = 0;
    for (; offset < file.size(); ++chunk) {
        const subject at{gltf_table::file, chunk};
        const std::uint64_t left = file.size() - offset;
        if (left < chunk_head_bytes)
            refuse(refusal_reason::glb_chunk_head_truncated, at, left, chunk_head_bytes);
        const std::uint32_t length = file.u32(offset);
        const std::uint32_t type = file.u32(offset + 4);
        if (length == 0)
            refuse(refusal_reason::glb_chunk_empty, at);
        if (length % 4 != 0)
            refuse(refusal_reason::glb_chunk_unpadded, at, length, 4);
        if (length > left - chunk_head_bytes)
            refuse(refusal_reason::glb_chunk_past_length, at, length, left - chunk_head_bytes);
        const std::uint64_t body = offset + chunk_head_bytes;
        if (chunk == 0) {
            if (type != json_chunk)
                refuse(refusal_reason::glb_json_not_first, at, type, json_chunk);
            require_within(limits::json_bytes, length, {gltf_table::json, 0});
            result.json = file.slice(body, length).about({gltf_table::json, 0});
        } else if (type == json_chunk || (type == binary_chunk && result.binary)) {
            refuse(refusal_reason::glb_chunk_repeated, at, type);
        } else if (type == binary_chunk) {
            if (chunk != 1)
                refuse(refusal_reason::glb_binary_not_second, at, chunk, 1);
            result.binary = file.slice(body, length).about({gltf_table::buffers, 0});
        }
        // Any other chunk is skipped, as the format asks, with its length checked above.
        offset = body + length;
    }
    if (chunk == 0)
        refuse(refusal_reason::glb_json_not_first, subject{}, 0, json_chunk);
    return result;
}

} // namespace khaoz::render::gltf
