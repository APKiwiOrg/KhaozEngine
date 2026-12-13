#include "manifest_rows.hpp"

#include "abi/utf8.hpp"

#include <bit>
#include <cstring>
#include <limits>
#include <span>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using u8 = std::uint8_t;
using u16 = std::uint16_t;
using u32 = std::uint32_t;
using i32 = std::int32_t;
using i64 = std::int64_t;

enum class scalar : u8 {
    invalid,
    boolean = 1,
    byte = 2,
    material = 3,
    count = 4,
    integer = 7,
    wide = 8,
    single = 9,
    utf8 = 11,
    bytes = 12,
    raw_utf16_le = 0x10
};
template <class T> constexpr scalar type_code = scalar::invalid;
template <> constexpr scalar type_code<bool> = scalar::boolean;
template <> constexpr scalar type_code<u8> = scalar::byte;
template <> constexpr scalar type_code<u16> = scalar::material;
template <> constexpr scalar type_code<u32> = scalar::count;
template <> constexpr scalar type_code<i32> = scalar::integer;
template <> constexpr scalar type_code<i64> = scalar::wide;
template <> constexpr scalar type_code<float> = scalar::single;

u32 narrow(std::size_t size) {
    if (size > std::numeric_limits<u32>::max())
        throw invalid_manifest_row{};
    return static_cast<u32>(size);
}

template <typename T>
using bits = std::conditional_t<sizeof(T) == 8, std::uint64_t,
                                std::conditional_t<sizeof(T) == 4, u32, std::conditional_t<sizeof(T) == 2, u16, u8>>>;

class writer {
  public:
    template <class T> void number(u32 id, T value) {
        static_assert(type_code<T> != scalar::invalid);
        header(id, type_code<T>, true, sizeof(T));
        append(std::bit_cast<bits<T>>(value));
    }

    void string(u32 id, const nullable_manifest_text& value) {
        if (!value) {
            header(id, scalar::utf8, false, 0);
            return;
        }
        if (const auto* units = std::get_if<std::u16string>(&*value)) {
            if (units->size() > std::numeric_limits<u32>::max() / 2)
                throw invalid_manifest_row{};
            header(id, scalar::raw_utf16_le, true, narrow(units->size() * 2));
            for (const auto unit : *units)
                append(static_cast<u16>(unit));
            return;
        }
        const auto& bytes = std::get<std::string>(*value);
        if (!abi::valid_utf8(bytes))
            throw invalid_manifest_row{};
        header(id, scalar::utf8, true, narrow(bytes.size()));
        bytes_ += bytes;
    }

    void density(const std::vector<std::byte>& bytes) {
        header(34, scalar::bytes, true, narrow(bytes.size()));
        if (!bytes.empty()) {
            const auto offset = bytes_.size();
            bytes_.resize(offset + bytes.size());
            std::memcpy(bytes_.data() + offset, bytes.data(), bytes.size());
        }
    }

    void tags(u32 id, const std::optional<manifest_text_rows>& values) {
        if (!values) {
            header(id, type_code<u32>, false, 0);
            return;
        }
        number(id, narrow(values->size()));
        for (const auto& tag : *values)
            string(id + 1, tag);
    }

    void action(u32 id, block_action action, bool present) {
        if (action > block_action::replace || (action == block_action::replace) != present)
            throw invalid_manifest_row{};
        number(id, static_cast<u8>(action));
    }

    std::string finish() {
        for (unsigned i = 0; i < 4; ++i)
            bytes_[i] = static_cast<char>((fields_ >> (8U * i)) & 0xffU);
        return std::move(bytes_);
    }

  private:
    template <class T> void append(T value) {
        for (unsigned i = 0; i < sizeof(T); ++i)
            bytes_.push_back(static_cast<char>((static_cast<std::uint64_t>(value) >> (8U * i)) & 0xffU));
    }

    void header(u32 id, scalar type, bool present, u32 length) {
        if (fields_ == std::numeric_limits<u32>::max())
            throw invalid_manifest_row{};
        ++fields_;
        append(id);
        append(static_cast<u8>(type));
        append(static_cast<u8>(present));
        append(length);
    }

    std::string bytes_ = std::string(4, '\0');
    u32 fields_ = 0;
};

class reader {
  public:
    explicit reader(std::string_view data) : bytes_(data), fields_(take<u32>()) {}

    template <class T> T number(u32 id) {
        static_assert(type_code<T> != scalar::invalid);
        if (!header(id, type_code<T>) || length_ != sizeof(T))
            throw invalid_manifest_row{};
        if constexpr (std::is_same_v<T, bool>) {
            const auto value = take<u8>();
            if (value > 1)
                throw invalid_manifest_row{};
            return value != 0;
        } else {
            return std::bit_cast<T>(take<bits<T>>());
        }
    }

    u32 count(u32 id) {
        const auto value = number<u32>(id);
        if (value > fields_ || value > bytes_.size() / 10)
            throw invalid_manifest_row{};
        return value;
    }

    nullable_manifest_text string(u32 id) {
        const bool raw = bytes_.size() >= 5 && static_cast<u8>(bytes_[4]) == static_cast<u8>(scalar::raw_utf16_le);
        if (!header(id, raw ? scalar::raw_utf16_le : scalar::utf8))
            return std::nullopt;
        if (raw) {
            if ((length_ & 1U) != 0)
                throw invalid_manifest_row{};
            std::u16string units(length_ / 2, u'\0');
            for (auto& unit : units)
                unit = static_cast<char16_t>(take<u16>());
            return units;
        }
        const auto value = bytes_.substr(0, length_);
        if (!abi::valid_utf8(value))
            throw invalid_manifest_row{};
        bytes_.remove_prefix(length_);
        return std::string(value);
    }

    std::vector<std::byte> density() {
        if (!header(34, scalar::bytes))
            throw invalid_manifest_row{};
        const auto data = std::as_bytes(std::span(bytes_.substr(0, length_)));
        bytes_.remove_prefix(length_);
        return {data.begin(), data.end()};
    }

    std::optional<manifest_text_rows> tags(u32 id) {
        if (!header(id, type_code<u32>))
            return std::nullopt;
        if (length_ != 4)
            throw invalid_manifest_row{};
        manifest_text_rows values;
        for (auto n = take<u32>(); n != 0; --n)
            values.push_back(string(id + 1));
        return values;
    }

    block_action action(u32 id) {
        const auto value = static_cast<block_action>(number<u8>(id));
        if (value > block_action::replace)
            throw invalid_manifest_row{};
        return value;
    }

    bool done() const { return fields_ == 0 && bytes_.empty(); }

  private:
    template <class T> T take() {
        if (bytes_.size() < sizeof(T))
            throw invalid_manifest_row{};
        std::uint64_t value = 0;
        for (unsigned i = 0; i < sizeof(T); ++i)
            value |= static_cast<std::uint64_t>(static_cast<u8>(bytes_[i])) << (8U * i);
        bytes_.remove_prefix(sizeof(T));
        return static_cast<T>(value);
    }

    bool header(u32 id, scalar type) {
        if (fields_ == 0 || take<u32>() != id || take<u8>() != static_cast<u8>(type))
            throw invalid_manifest_row{};
        --fields_;
        const auto present = take<u8>();
        length_ = take<u32>();
        if (present > 1 || (present == 0 && length_ != 0) || length_ > bytes_.size())
            throw invalid_manifest_row{};
        return present != 0;
    }

    std::string_view bytes_;
    u32 fields_;
    u32 length_ = 0;
};

void write_layer(writer& out, const manifest_foliage& l) {
    out.string(27, l.id);
    out.number(28, l.plane);
    out.number(29, l.origin_x);
    out.number(30, l.origin_z);
    out.number(31, l.cell_size);
    out.number(32, l.width);
    out.number(33, l.height);
    out.density(required_row(l.density));
    out.number(35, l.seed);
    out.number(36, l.spacing);
    out.number(37, l.scale_min);
    out.number(38, l.scale_max);
    out.number(39, l.root_offset);
    out.number(40, narrow(required_row(l.archetypes).size()));
    for (const auto& item : required_row(l.archetypes)) {
        const auto& model = required_row(item);
        out.string(41, model.id);
        out.number(42, model.weight);
    }
    out.number(43, narrow(l.allowed_underlays.size()));
    for (auto id : l.allowed_underlays)
        out.number(44, id);
    out.number(45, l.exclude_indoors);
    out.number(46, l.exclude_solid_objects);
    out.number(47, l.door_clearance);
    out.number(48, l.edge_fade);
}

manifest_foliage read_layer(reader& in) {
    manifest_foliage l;
    l.id = required_row(in.string(27));
    l.plane = in.number<i32>(28);
    l.origin_x = in.number<float>(29);
    l.origin_z = in.number<float>(30);
    l.cell_size = in.number<float>(31);
    l.width = in.number<i32>(32);
    l.height = in.number<i32>(33);
    l.density = in.density();
    l.seed = in.number<i32>(35);
    l.spacing = in.number<float>(36);
    l.scale_min = in.number<float>(37);
    l.scale_max = in.number<float>(38);
    l.root_offset = in.number<float>(39);
    auto& models = l.archetypes.emplace();
    for (auto n = in.count(40); n != 0; --n)
        models.emplace_back(foliage_archetype{required_row(in.string(41)), in.number<float>(42)});
    for (auto n = in.count(43); n != 0; --n)
        l.allowed_underlays.push_back(in.number<u16>(44));
    l.exclude_indoors = in.number<bool>(45);
    l.exclude_solid_objects = in.number<bool>(46);
    l.door_clearance = in.number<float>(47);
    l.edge_fade = in.number<float>(48);
    return l;
}

} // namespace

std::string encode_manifest_rows(const manifest& m) {
    writer out;
    out.number(1, static_cast<u32>(m.format_version));
    out.string(2, m.id);
    out.string(3, m.display_name);
    out.number(4, m.tile_size);
    out.number(5, m.plane_count);
    out.number(6, m.plane_height);
    out.number(7, m.next_object_id);
    out.number(8, narrow(required_row(m.catalog_paths).size()));
    out.number(9, narrow(required_row(m.regions).size()));
    out.number(10, narrow(required_row(m.markers).size()));
    for (const auto& path : required_row(m.catalog_paths))
        out.string(11, path);
    for (const auto& item : required_row(m.regions)) {
        const auto& region = required_row(item);
        out.number(12, true);
        out.number(13, region.rx);
        out.number(14, region.rz);
        out.string(15, region.hash);
    }
    for (const auto& item : required_row(m.markers)) {
        const auto& marker = required_row(item);
        out.number(16, true);
        out.string(17, marker.name);
        out.number(18, marker.x);
        out.number(19, marker.z);
        out.number(20, marker.plane);
        out.tags(21, marker.tags);
    }
    out.string(23, m.schema);
    out.string(24, m.source_name);
    out.action(25, m.foliage_action, m.foliage_layers.has_value());
    if (m.foliage_layers) {
        out.number(26, narrow(m.foliage_layers->size()));
        for (const auto& layer : *m.foliage_layers)
            write_layer(out, required_row(layer));
    }
    out.action(49, m.clearance_action, m.clearance.has_value());
    if (m.clearance) {
        const auto& c = *m.clearance;
        out.string(50, c.mesh_root);
        out.number(51, c.cell_size);
        out.string(52, c.waiver_tag);
        out.number(53, narrow(required_row(c.rules).size()));
        for (const auto& item : required_row(c.rules)) {
            const auto& rule = required_row(item);
            out.string(54, rule.name);
            out.number(55, rule.tolerance);
            out.tags(56, rule.subject_tags);
            out.tags(58, rule.obstacle_tags);
        }
    }
    return out.finish();
}

bool decode_manifest_rows(std::string_view bytes, manifest& value) {
    try {
        reader in(bytes);
        manifest m;
        m.format_version = static_cast<i32>(in.number<u32>(1));
        m.id = in.string(2);
        m.display_name = in.string(3);
        m.tile_size = in.number<float>(4);
        m.plane_count = in.number<i32>(5);
        m.plane_height = in.number<float>(6);
        m.next_object_id = in.number<i64>(7);
        const auto paths = in.count(8);
        const auto regions = in.count(9);
        const auto markers = in.count(10);
        auto& path_rows = m.catalog_paths.emplace();
        auto& region_rows = m.regions.emplace();
        auto& marker_rows = m.markers.emplace();
        for (u32 i = 0; i < paths; ++i)
            path_rows.push_back(in.string(11));
        for (u32 i = 0; i < regions; ++i) {
            if (!in.number<bool>(12))
                return false;
            region_rows.emplace_back(manifest_region{in.number<i32>(13), in.number<i32>(14), in.string(15)});
        }
        for (u32 i = 0; i < markers; ++i) {
            if (!in.number<bool>(16))
                return false;
            marker_rows.emplace_back(manifest_marker{required_row(in.string(17)), in.number<i32>(18),
                                                     in.number<i32>(19), in.number<i32>(20), in.tags(21)});
        }
        m.schema = in.string(23);
        m.source_name = required_row(in.string(24));
        m.foliage_action = in.action(25);
        if (m.foliage_action == block_action::replace) {
            auto& layers = m.foliage_layers.emplace();
            for (auto n = in.count(26); n != 0; --n)
                layers.emplace_back(read_layer(in));
        }
        m.clearance_action = in.action(49);
        if (m.clearance_action == block_action::replace) {
            auto& c = m.clearance.emplace();
            c.mesh_root = required_row(in.string(50));
            c.cell_size = in.number<float>(51);
            c.waiver_tag = in.string(52);
            auto& rules = c.rules.emplace();
            for (auto n = in.count(53); n != 0; --n) {
                auto& r = rules.emplace_back().emplace();
                r.name = required_row(in.string(54));
                r.tolerance = in.number<float>(55);
                r.subject_tags = in.tags(56);
                r.obstacle_tags = in.tags(58);
                if (!r.subject_tags || !r.obstacle_tags)
                    return false;
            }
        }
        refusal_detail error;
        if (!in.done() || !index_manifest(m, {manifest_input_tag::trusted_live, {}, {}}, error) ||
            marker_rows.size() != markers)
            return false;
        value = std::move(m);
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

} // namespace khaoz::worlddata::tiles
