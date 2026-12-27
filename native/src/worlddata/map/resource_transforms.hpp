#pragma once

#include "root_block.hpp"

#include <span>

namespace khaoz::worlddata::map {

struct effective_transform {
    double x;
    double y;
    double z;
    double yaw_radians;
    double scale;
};

struct standalone_transform {
    std::string_view kind;
    std::string_view owner_id;
    effective_transform pose;
    std::string_view source_digest;
};

class resource_transforms_block final : public root_block {
  public:
    ~resource_transforms_block() override;

    [[nodiscard]] std::span<const standalone_transform> rows() const noexcept;
    void write(form_writer& out) const override;

  private:
    friend std::unique_ptr<const root_block> read_resource_transforms(const json_value&, std::string_view);

    resource_transforms_block();
    struct storage;
    std::unique_ptr<storage> storage_;
};

[[nodiscard]] std::unique_ptr<const root_block> read_resource_transforms(const json_value& value,
                                                                         std::string_view path);

namespace prefab_wire {
void require_effective_transform(const json_value& value, std::string_view path);
[[nodiscard]] effective_transform read_effective_transform(const fp::FpScope& scope, const json_value& value,
                                                           std::string_view path);
void write_effective_transform(form_writer& out, const effective_transform& pose);
[[nodiscard]] std::string_view child_kind(const json_value& value, std::string_view path);
} // namespace prefab_wire

} // namespace khaoz::worlddata::map
