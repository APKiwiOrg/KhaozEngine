#pragma once

#include "prefab_records.hpp"

#include <map>

namespace khaoz::worlddata::map::prefab_document {

class transfer_index {
  public:
    explicit transfer_index(std::span<const prefab_binding_transfer> transfers);
    void check_removed(const prefab_instance& instance) const;

  private:
    struct source {
        std::map<std::pair<std::string_view, std::string_view>, const prefab_binding_transfer*> by_child;
        std::vector<const prefab_binding_transfer*> ordered;
    };
    std::map<std::string_view, source> transfers_;
};

void check_bindings(const prefab_bindings& bindings);
void check_transfer(const prefab_binding_transfer& transfer);
void check_attachments(std::span<const prefab_attachment_transfer> attachments);

} // namespace khaoz::worlddata::map::prefab_document
