#include "asset_graph.hpp"

#include "normal_form.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

void write_resource(form_writer& writer, const asset_resource& row) {
    writer.object({{"id", [&] { writer.text(row.reference.id); }},
                   {"path", [&] { writer.text(row.reference.path); }},
                   {"sha256", [&] { writer.text(row.reference.sha256); }},
                   {"payloadVersion", [&] { writer.integer(row.reference.payload_version); }},
                   {"kind", [&] { writer.text(asset_kind_name(row.kind)); }},
                   {"dependencies", [&] {
                        writer.array([&] {
                            for (const auto& id : row.dependencies)
                                writer.text(id);
                        });
                    }}});
}

} // namespace

const verified_asset_resource* asset_graph::find_resource(std::string_view id) const noexcept {
    const auto found = resource_ids_.find(id);
    return found == resource_ids_.end() ? nullptr : resources_[found->second].get();
}

const asset_descriptor* asset_graph::find_asset(std::string_view id) const noexcept {
    const auto found = asset_ids_.find(id);
    return found == asset_ids_.end() ? nullptr : assets_[found->second].get();
}

void asset_graph::finish() {
    std::ranges::sort(roots_, ordinal_less{}, &asset_reference::id);
    sorted_assets_.reserve(assets_.size());
    for (const auto& [id, index] : asset_ids_)
        sorted_assets_.push_back(assets_[index].get());

    const fp::FpScope scope;
    std::string buffer;
    sha256_stream stream;
    form_writer writer(scope, buffer, member_order::written, stream);
    writer.object({{"closureVersion", [&] { writer.integer(1); }},
                   {"resources", [&] {
                        writer.array([&] {
                            for (const auto& [id, index] : resource_ids_)
                                write_resource(writer, resource_at(index).declaration());
                        });
                    }}});
    writer.flush();
    hash_ = hex_text(stream.digest());
}

} // namespace khaoz::worlddata::map
