#include "physics/shapes/authored_hull.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <optional>
#include <set>

namespace khaoz::physics {
namespace {

using Triple = std::array<double, 3>;
using Triangle = std::array<uint32_t, 3>;

Triple components(khaoz_vec3 point) { return {point.x, point.y, point.z}; }

class DeterminantExpansion {
  public:
    void add(double incoming) {
        size_t next = 0;
        for (size_t i = 0; i < size_; ++i) {
            const double value = incoming + terms_[i];
            const double back = value - incoming;
            const double residual = (incoming - (value - back)) + (terms_[i] - back);
            if (residual != 0)
                terms_[next++] = residual;
            incoming = value;
        }
        if (incoming != 0)
            terms_[next++] = incoming;
        size_ = next;
    }

    void minor(const Triple& a, const Triple& b, const Triple& c, int sign) {
        for (size_t i = 0; i < 3; ++i) {
            const size_t j = (i + 1) % 3;
            const size_t k = (i + 2) % 3;
            product(a[i] * b[j], sign * c[k]);
            product(a[i] * b[k], -sign * c[j]);
        }
    }

    int sign() const { return size_ == 0 ? 0 : (terms_[size_ - 1] > 0 ? 1 : -1); }

  private:
    void product(double pair, double last) {
        const double rounded = pair * last;
        add(std::fma(pair, last, -rounded));
        add(rounded);
    }

    // Each of the 24 binary32 triple products contributes at most two binary64 components.
    std::array<double, 48> terms_{};
    size_t size_ = 0;
};

bool collinear(const AuthoredPlane& plane) {
    const auto a = components(plane.a);
    const auto b = components(plane.b);
    const auto c = components(plane.c);
    for (size_t i = 0; i < 3; ++i) {
        const size_t j = (i + 1) % 3;
        DeterminantExpansion area;
        area.add(a[i] * b[j]);
        area.add(b[i] * c[j]);
        area.add(c[i] * a[j]);
        area.add(-a[j] * b[i]);
        area.add(-b[j] * c[i]);
        area.add(-c[j] * a[i]);
        if (area.sign() != 0)
            return false;
    }
    return true;
}

struct Hull {
    std::span<const khaoz_vec3> points;
    std::vector<Triangle> triangles;

    AuthoredPlane plane(const Triangle& face) const { return {points[face[0]], points[face[1]], points[face[2]]}; }

    void extend(uint32_t point) {
        std::set<std::pair<uint32_t, uint32_t>> horizon;
        std::erase_if(triangles, [&](const Triangle& face) {
            if (plane(face).side(points[point]) <= 0)
                return false;
            for (size_t edge = 0; edge < 3; ++edge) {
                const auto a = face[edge];
                const auto b = face[(edge + 1) % 3];
                if (!horizon.erase({b, a}))
                    horizon.emplace(a, b);
            }
            return true;
        });
        for (const auto& [a, b] : horizon)
            triangles.push_back({a, b, point});
    }

    std::vector<uint32_t> corners() const {
        struct Incidence {
            std::array<AuthoredPlane, 2> planes{};
            size_t count = 0;
        };
        std::vector<Incidence> incident(points.size());
        for (const auto& face : triangles) {
            const auto surface = plane(face);
            for (const auto vertex : face) {
                auto& item = incident[vertex];
                if (item.count == 3)
                    continue;
                auto known = std::span(item.planes).first(item.count);
                if (std::none_of(known.begin(), known.end(), [&](const AuthoredPlane& previous) {
                        return previous.side(surface.a) == 0 && previous.side(surface.b) == 0 &&
                               previous.side(surface.c) == 0;
                    })) {
                    if (item.count < 2)
                        item.planes[item.count] = surface;
                    ++item.count;
                }
            }
        }
        // Face interiors have one incident support plane and open edges have exactly two.
        std::vector<uint32_t> result;
        for (size_t i = 0; i < incident.size(); ++i)
            if (incident[i].count == 3)
                result.push_back(uint32_t(i));
        return result;
    }
};

} // namespace

int AuthoredPlane::side(khaoz_vec3 point) const {
    const auto first = components(a);
    const auto second = components(b);
    const auto third = components(c);
    const auto fourth = components(point);
    for (size_t i = 0; i < 3; ++i)
        if (first[i] == second[i] && first[i] == third[i] && first[i] == fourth[i])
            return 0;
    // Homogeneous minors avoid rounding coordinate differences across the binary32 exponent range.
    DeterminantExpansion determinant;
    determinant.minor(second, third, fourth, 1);
    determinant.minor(first, third, fourth, -1);
    determinant.minor(first, second, fourth, 1);
    determinant.minor(first, second, third, -1);
    return determinant.sign();
}

namespace {
std::optional<std::array<uint32_t, 3>> tetrahedron(std::span<const khaoz_vec3> points) {
    if (points.size() < 4 || points.size() > UINT32_MAX)
        return {};
    uint32_t b = 1;
    while (b < points.size() && components(points[b]) == components(points[0]))
        ++b;
    if (b == points.size())
        return {};
    uint32_t c = b + 1;
    while (c < points.size() && collinear({points[0], points[b], points[c]}))
        ++c;
    if (c == points.size())
        return {};
    const AuthoredPlane base{points[0], points[b], points[c]};
    uint32_t d = c + 1;
    while (d < points.size() && base.side(points[d]) == 0)
        ++d;
    if (d == points.size())
        return {};
    return std::array{b, c, d};
}
} // namespace

bool has_authored_volume(std::span<const khaoz_vec3> points) { return tetrahedron(points).has_value(); }

std::vector<uint32_t> authored_hull_corners(std::span<const khaoz_vec3> points) {
    const auto seed = tetrahedron(points);
    if (!seed)
        return {};
    const auto [b, c, d] = *seed;
    const AuthoredPlane base{points[0], points[b], points[c]};
    Hull hull{points, {{0, b, c}, {0, d, b}, {0, c, d}, {b, d, c}}};
    if (base.side(points[d]) > 0)
        for (auto& face : hull.triangles)
            std::swap(face[0], face[1]);
    for (uint32_t i = 1; i < points.size(); ++i)
        if (i != b && i != c && i != d)
            hull.extend(i);
    return hull.corners();
}

} // namespace khaoz::physics
