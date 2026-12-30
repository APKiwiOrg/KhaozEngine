#include "scene_shape_reach.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <exception>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

constexpr double reach_infinity = std::numeric_limits<double>::infinity();
constexpr std::uint32_t discovery_shape_magic = 0x4b45434c;
constexpr std::size_t compound_depth = 16;

struct malformed_shape final : std::exception {};

double outward_norm(double x, double y, double z) noexcept {
    return std::nextafter(std::sqrt(x * x + y * y + z * z), reach_infinity);
}

struct child_frame {
    double translation = 0;
    double scale = 1;
};

class shape_reader {
  public:
    explicit shape_reader(std::span<const std::byte> bytes) noexcept : bytes_(bytes) {}

    [[nodiscard]] bool empty() const noexcept { return bytes_.empty(); }

    std::uint8_t byte() {
        if (bytes_.empty())
            throw malformed_shape{};
        const auto value = std::to_integer<std::uint8_t>(bytes_.front());
        bytes_ = bytes_.subspan(1);
        return value;
    }

    std::uint32_t word() {
        if (bytes_.size() < 4)
            throw malformed_shape{};
        std::uint32_t value = 0;
        for (unsigned shift = 0; shift < 32; shift += 8)
            value |= static_cast<std::uint32_t>(byte()) << shift;
        return value;
    }

    std::uint32_t count(std::uint32_t width) {
        const auto size = word();
        if (size > static_cast<std::uint32_t>(std::numeric_limits<std::int32_t>::max()) || size > bytes_.size() / width)
            throw malformed_shape{};
        return size;
    }

    child_frame transform() {
        const auto translation = norm();
        const auto x = single();
        const auto y = single();
        const auto z = single();
        const auto w = single();
        const auto v2 = x * x + y * y + z * z;
        const auto scale = std::sqrt(std::max(1.0, 1 + 4 * v2 * (v2 + w * w - 1)));
        return {translation, std::nextafter(scale, reach_infinity)};
    }

    double leaf(std::uint8_t tag) {
        switch (tag) {
        case 1:
            return points(count(12));
        case 2: {
            const auto vertices = count(12);
            const auto radius = points(vertices);
            const auto indices = count(4);
            if (indices % 3 != 0)
                throw malformed_shape{};
            for (std::uint32_t index = 0; index < indices; ++index)
                if (word() >= vertices)
                    throw malformed_shape{};
            return radius;
        }
        case 3:
        case 4: {
            const auto x = positive();
            const auto y = positive();
            const auto z = tag == 4 ? positive() : 0;
            return outward_norm(x, y, z);
        }
        default:
            throw malformed_shape{};
        }
    }

  private:
    double single() {
        const auto number = std::bit_cast<float>(word());
        if (!std::isfinite(number))
            throw malformed_shape{};
        return number;
    }

    double positive() {
        const auto number = single();
        if (number <= 0)
            throw malformed_shape{};
        return number;
    }

    double norm() {
        const auto x = single();
        const auto y = single();
        const auto z = single();
        return outward_norm(x, y, z);
    }

    double points(std::uint32_t count_points) {
        if (count_points == 0)
            throw malformed_shape{};
        double radius = 0;
        for (std::uint32_t index = 0; index < count_points; ++index)
            radius = std::max(radius, norm());
        return radius;
    }

    std::span<const std::byte> bytes_;
};

double shape(shape_reader& reader) {
    struct compound {
        std::uint32_t left = 0;
        double radius = 0;
        child_frame child;
    };
    std::array<compound, compound_depth> pending{};
    std::size_t depth = 0;
    while (true) {
        const auto tag = reader.byte();
        if (tag == 5) {
            if (depth == pending.size())
                throw malformed_shape{};
            const auto children = reader.count(29);
            if (children == 0)
                throw malformed_shape{};
            pending[depth++] = {children, 0, reader.transform()};
            continue;
        }
        auto radius = reader.leaf(tag);
        while (depth != 0) {
            auto& parent = pending[depth - 1];
            radius = std::nextafter(parent.child.translation + parent.child.scale * radius, reach_infinity);
            parent.radius = std::max(parent.radius, radius);
            if (--parent.left != 0) {
                parent.child = reader.transform();
                break;
            }
            radius = parent.radius;
            --depth;
        }
        if (depth == 0)
            return radius;
    }
}

} // namespace

scene_reach_result read_scene_shape_reach(std::span<const std::byte> payload) noexcept {
    try {
        const fp::FpScope scope;
        shape_reader reader(payload);
        if (payload.size() < 4 || reader.word() != discovery_shape_magic)
            return 0.0;
        if (reader.byte() != 1)
            throw malformed_shape{};
        const auto radius = shape(reader);
        if (!reader.empty())
            throw malformed_shape{};
        return radius;
    } catch (const malformed_shape&) {
        return refusal(refusal_reason::schema_malformed).operation("SceneShape.Discovery");
    }
}

double scene_shape_reach::resource(const std::optional<std::string>& id, scene_scan& scan) {
    if (!id)
        return 0;
    auto& radii = radii_ ? *radii_ : radii_.emplace();
    if (const auto known = radii.find(*id); known != radii.end())
        return known->second;
    require(scan.retain_bytes(96U + 2U * utf16_length(*id)));
    const auto* resource = graph_ ? graph_->find_resource(*id) : nullptr;
    if (resource == nullptr)
        reject(refusal(refusal_reason::asset_payload_not_captured).resource_id(std::string_view(*id)));
    require(scan.scan(resource->bytes().size()));
    auto decoded = read_scene_shape_reach(resource->bytes());
    if (const auto* error = std::get_if<refusal>(&decoded))
        reject(*error);
    const auto radius = *std::get_if<double>(&decoded);
    radii.emplace(resource->declaration().reference.id, radius);
    return radius;
}

scene_reach_result scene_shape_reach::radius(const asset_descriptor& asset, scene_scan& scan) noexcept {
    try {
        const auto collision = resource(asset.collision_resource_id, scan);
        return std::max(collision, resource(asset.selection_resource_id, scan));
    } catch (const limit_reached& error) {
        return error.detail;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
