#pragma once

#include "scene_acquisition_admission.hpp"
#include "surface_pages.hpp"
#include "surface_payload_stamps.hpp"
#include "surface_records.hpp"

#include <array>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <tuple>
#include <vector>

namespace khaoz::worlddata::map {

class effective_product;
class scene_source;
class scoped_acquisition;
struct space_query_limits;

using scene_query_profile = std::array<std::int32_t, 13>;

[[nodiscard]] scene_query_profile scene_query_key(const space_query_limits& limits) noexcept;

struct scene_dependency_work {
    std::size_t native_queries = 0;
    std::size_t resolutions = 0;
    std::size_t resolved_products = 0;
};

class scene_dependency_store {
    struct file_key {
        surface_file_kind kind;
        std::array<char, 64> digest;

        auto operator<=>(const file_key&) const = default;
    };

    using stamps = std::map<file_key, surface_file_stamp>;

  public:
    class payload_capture {
      public:
        explicit payload_capture(scene_dependency_store& store);
        payload_capture(const payload_capture&) = delete;
        payload_capture& operator=(const payload_capture&) = delete;
        ~payload_capture();
        [[nodiscard]] surface_payload_observer observer() noexcept;

      private:
        friend class scene_dependency_store;

        void read(surface_file_kind kind, std::string_view digest) noexcept;
        void discard() noexcept;

        scene_dependency_store& store_;
        stamps files_;
        bool valid_;
    };

    scene_dependency_store(const scene_source& generation, scene_acquisition_admission& admission);
    scene_dependency_store(const scene_dependency_store&) = delete;
    scene_dependency_store& operator=(const scene_dependency_store&) = delete;

    [[nodiscard]] const scene_source& generation() const noexcept { return generation_; }
    [[nodiscard]] const scene_dependency_work& work() const noexcept { return work_; }
    [[nodiscard]] scene_acquisition_admission& admission() const noexcept { return admission_; }
    [[nodiscard]] std::uint64_t cached_preparation_bytes() const { return cache_.bytes(); }
    [[nodiscard]] std::uint64_t cached_inventory_bytes() const noexcept;
    void begin_native_pass();
    [[nodiscard]] std::shared_ptr<const scoped_acquisition>
    borrow_query(patch_key_view key, const scene_query_profile& limits,
                 scene_acquisition_admission::workspace& workspace);
    void
    remember_query(patch_key_view key, const scene_query_profile& limits,
                   std::shared_ptr<const scoped_acquisition> view, std::uint64_t bytes, payload_capture& capture,
                   std::optional<std::vector<std::shared_ptr<const scene_acquisition_admission::retention>>> patches);
    void record_query(patch_key_view key);
    /// Notes records that a pass has read without a search, whose names live as long as the generation.
    void record_lone(std::span<const record_ref> records);

    [[nodiscard]] bool same_resolution(std::span<const std::string_view> owners,
                                       std::span<const std::string_view> declared, const scene_query_profile& limits);
    [[nodiscard]] std::shared_ptr<const effective_product> borrow_resolution();
    void break_resolution_run() noexcept;
    void forget_cached_resolution() noexcept;
    void remember_resolution(std::shared_ptr<const effective_product> product, payload_capture& capture);

  private:
    struct query_key {
        patch_key_view patch;
        scene_query_profile limits;
    };
    struct query_order {
        bool operator()(const query_key& left, const query_key& right) const noexcept;
    };
    struct cached_query {
        std::vector<std::shared_ptr<const scene_acquisition_admission::retention>> patches;
        std::shared_ptr<const scoped_acquisition> view;
        std::uint64_t bytes = 0;
        stamps files{};
    };
    struct resolution_key {
        std::vector<std::string_view> owners;
        std::vector<std::string_view> declared;
        std::vector<patch_key_view> queries;
        std::vector<record_ref> lone;
        scene_query_profile limits;
    };
    struct cached_product {
        std::shared_ptr<const effective_product> product;
        std::uint64_t metadata;
        stamps files;
    };

    [[nodiscard]] patch_key_view pinned(patch_key_view key) const noexcept;
    void discard() noexcept;
    [[nodiscard]] bool matches(const stamps& files) const noexcept;
    [[nodiscard]] std::uint64_t resolution_metadata() const noexcept;

    const scene_source& generation_;
    scene_acquisition_admission& admission_;
    scene_dependency_work work_;
    std::map<query_key, cached_query, query_order> native_;
    std::vector<patch_key_view> queries_;
    std::vector<record_ref> lone_;
    std::optional<resolution_key> previous_;
    std::optional<cached_product> product_;
    scene_acquisition_admission::optional_workspace cache_;
    std::optional<std::filesystem::path> file_source_;
    payload_capture* active_capture_ = nullptr;
    bool stored_;
};

} // namespace khaoz::worlddata::map
