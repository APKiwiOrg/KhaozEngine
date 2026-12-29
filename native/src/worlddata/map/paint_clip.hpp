#pragma once

#include "posed_surface.hpp"
#include "refusal_error.hpp"
#include "scene_acquisition_admission.hpp"

#include "wide_rational.hpp"

#include <exception>
#include <forward_list>
#include <initializer_list>
#include <memory_resource>
#include <optional>
#include <span>

namespace khaoz::worlddata::map::paint {

class arithmetic {
    using limb_rows = std::pmr::forward_list<std::pmr::vector<std::uint64_t>>;

  public:
    class limb_scope {
      public:
        explicit limb_scope(arithmetic& owner) noexcept;
        limb_scope(const limb_scope&) = delete;
        limb_scope& operator=(const limb_scope&) = delete;
        ~limb_scope();

        void keep(std::initializer_list<const wide_rational*> values) noexcept;
        void prune(std::initializer_list<const wide_rational*> values) noexcept;
        void keep_all() noexcept;

      private:
        arithmetic& owner_;
        limb_rows::iterator start_;
    };

    explicit arithmetic(std::pmr::memory_resource& memory,
                        const scene_acquisition_admission::workspace* admission = nullptr);

    wide_rational add(const wide_rational& a, const wide_rational& b);
    wide_rational subtract(const wide_rational& a, const wide_rational& b);
    wide_rational multiply(const wide_rational& a, const wide_rational& b);
    wide_rational divide(const wide_rational& a, const wide_rational& b);
    int compare(const wide_rational& a, const wide_rational& b);
    int compare(const wide_xz& a, const wide_xz& b);
    wide_rational cross(wide_xz a, wide_xz b, wide_xz c);
    wide_rational copy(const wide_rational& value);
    [[nodiscard]] const scene_acquisition_admission::workspace* workspace() const noexcept;

  private:
    using operation = exact_status (wide_rational::*)(const wide_rational&, wide_rational_storage,
                                                      wide_rational&) const noexcept;
    wide_rational apply(operation run, const wide_rational& a, const wide_rational& b);

    std::span<std::uint64_t> limbs(std::size_t count);
    void grow(std::pmr::vector<std::uint64_t>& rows, std::size_t& capacity, std::size_t count);

    std::optional<scene_acquisition_admission::workspace> workspace_;
    std::pmr::monotonic_buffer_resource limbs_;
    std::optional<limb_rows> counted_limbs_;
    std::pmr::vector<std::uint64_t> compare_;
    std::pmr::vector<std::uint64_t> scratch_;
    std::size_t compare_capacity_ = 0;
    std::size_t scratch_capacity_ = 0;
};

using polygon = std::pmr::vector<wide_xz>;

struct bounds {
    wide_xz minimum;
    wide_xz maximum;
};

void distinct(arithmetic& math, polygon& points);
int area_sign(arithmetic& math, std::span<const wide_xz> points);
void normalize(arithmetic& math, polygon& points);
bounds polygon_bounds(arithmetic& math, std::span<const wide_xz> points);
bool overlaps(arithmetic& math, const bounds& a, const bounds& b);
polygon half_plane(arithmetic& math, std::span<const wide_xz> source, wide_xz a, wide_xz b, int winding,
                   std::pmr::memory_resource& memory, bool own_vertices = false);
struct intersection {
    std::span<const wide_xz> source;
    std::span<const wide_xz> clip;
};

polygon intersect(arithmetic& math, intersection input, std::pmr::memory_resource& memory);
exact_point lift(arithmetic& math, const surface_triangle& triangle, wide_xz point);

struct precision_error final : std::exception {};

template <typename T, typename... Other> T take(std::variant<T, refusal, Other...>&& result) {
    if (auto* value = std::get_if<T>(&result))
        return std::move(*value);
    if (const auto* refused = std::get_if<refusal>(&result))
        reject(*refused);
    throw precision_error{};
}

} // namespace khaoz::worlddata::map::paint
