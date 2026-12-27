#pragma once

#include "prefab_records.hpp"

namespace khaoz::worlddata::map {

class prefab_set_block final : public root_block {
  public:
    ~prefab_set_block() override;

    [[nodiscard]] const prefab_set_records& data() const noexcept;
    void write(form_writer& out) const override;
    void check_copy_size(std::int64_t limit) const;

  private:
    friend std::unique_ptr<const root_block> read_prefab_set(const json_value&, std::string_view);

    prefab_set_block();
    struct storage;
    std::unique_ptr<storage> storage_;
};

[[nodiscard]] std::unique_ptr<const root_block> read_prefab_set(const json_value& value, std::string_view path);

} // namespace khaoz::worlddata::map
