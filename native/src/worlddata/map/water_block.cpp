#include "water_block.hpp"

#include "map_root.hpp"
#include "water_domain_read.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <list>
#include <set>
#include <tuple>

namespace khaoz::worlddata::map {

struct water_block::storage {
    template <typename T> using buffers = std::list<std::unique_ptr<T[]>>;

    template <typename T> T* allocate(std::size_t count) {
        if (count == 0)
            return nullptr;
        auto& owner = std::get<buffers<T>>(lists);
        return owner.emplace_back(std::make_unique_for_overwrite<T[]>(count)).get();
    }

    std::string_view intern(std::string text) {
        const auto found = strings.lower_bound(text);
        if (found != strings.end() && *found == text)
            return *found;
        return *strings.emplace_hint(found, std::move(text));
    }

    std::tuple<buffers<water_medium>, buffers<water_body>, buffers<water_rect>, buffers<water_ring>,
               buffers<lattice_address>, buffers<record_ref>>
        lists;
    std::set<std::string, std::less<>> strings;
};

water_block::water_block(bool owning) : storage_(owning ? std::make_unique<storage>() : nullptr) {}
water_block::~water_block() = default;

std::unique_ptr<const root_block> water_block::retain_views(std::span<const water_medium> media,
                                                            std::span<const water_body> bodies) {
    auto result = std::unique_ptr<water_block>(new water_block(false));
    result->media_ = media;
    result->bodies_ = bodies;
    return result;
}

namespace {

using namespace water_wire;

float finite(const fp::FpScope& scope, const json_value& value, std::string_view path) {
    require_kind(value, json_kind::number, refusal_reason::schema_value_required, path);
    const auto token = value.number();
    float number{};
    if (json::parse_number(scope, token, number) == json::number_status::parsed && std::isfinite(number))
        return number;

    auto error = refusal(refusal_reason::value_nonfinite).field_path(path);
    double detail{};
    if (json::parse_number(scope, token, detail) == json::number_status::parsed && std::isfinite(detail))
        error.actual_number(detail);
    reject(error);
}

record_ref cover(const json_value& value, std::string_view path, auto& storage) {
    const fields members(value, std::array<std::string_view, 2>{"id", "anchor"}, path);
    const auto anchor_path = member_path(path, "anchor");
    const fields anchor(members[1], std::array<std::string_view, 3>{"surfaceId", "slotX", "slotZ"}, anchor_path);
    return {storage.intern(text(members[0], member_path(path, "id"))),
            {storage.intern(text(anchor[0], member_path(anchor_path, "surfaceId"))),
             decimal(anchor[1], member_path(anchor_path, "slotX")),
             decimal(anchor[2], member_path(anchor_path, "slotZ"))}};
}

water_body body(const fp::FpScope& scope, const json_value& value, std::string_view path, auto& storage) {
    constexpr std::array<std::string_view, 7> names{"id",     "surfaceY", "medium",     "renderMaterial",
                                                    "domain", "covers",   "displayName"};
    const fields members(value, names, path, 6);
    const auto domain = read_domain(storage, members[4], member_path(path, names[4]));
    const auto covers = rows(storage, members[5], member_path(path, names[5]),
                             [&](const json_value& item, std::string_view at) { return cover(item, at, storage); });
    const auto read_text = [&](std::size_t i) { return storage.intern(text(members[i], member_path(path, names[i]))); };
    return {
        read_text(0), finite(scope, members[1], member_path(path, names[1])),     read_text(2), read_text(3), domain,
        covers,       members.has(6) ? std::optional(read_text(6)) : std::nullopt};
}

} // namespace

std::unique_ptr<const root_block> read_water(const json_value& value, std::string_view path) {
    try {
        const fields members(value, std::array<std::string_view, 2>{"media", "bodies"}, "$");
        auto result = std::unique_ptr<water_block>(new water_block(true));
        auto& storage = *result->storage_;
        const fp::FpScope scope;
        result->media_ = rows(storage, members[0], "$.media", [&](const json_value& item, std::string_view at) {
            constexpr std::array<std::string_view, 3> names{"key", "kind", "wadeSpeedScale"};
            constexpr std::array<std::string_view, 1> kinds{"Water"};
            const fields medium(item, names, at);
            const auto key = storage.intern(text(medium[0], member_path(at, names[0])));
            (void)named(medium[1], member_path(at, names[1]), kinds, "MapWaterMediumKind");
            return water_medium{key, finite(scope, medium[2], member_path(at, names[2]))};
        });
        result->bodies_ = rows(storage, members[1], "$.bodies", [&](const json_value& item, std::string_view at) {
            return body(scope, item, at, storage);
        });
        return result;
    } catch (const json::invalid_text&) {
        reject(refusal(refusal_reason::schema_malformed).field_path(path));
    }
}

const water_block* map_root::water() const noexcept {
    const auto found = blocks_.find("water");
    return found != blocks_.end() ? static_cast<const water_block*>(found->second.get()) : nullptr;
}

} // namespace khaoz::worlddata::map
