#include "patch_write.hpp"

#include <utility>

namespace khaoz::worlddata::map::patch_wire {

void writer::separator() {
    if (!std::exchange(stack_.back().first, false))
        ++*bytes_;
}

void writer::before_value() {
    if (!stack_.empty() && !stack_.back().object)
        separator();
}

void writer::begin(bool object) {
    before_value();
    ++*bytes_;
    stack_.push_back({object});
}

void writer::end() {
    stack_.pop_back();
    ++*bytes_;
}

void writer::begin_object() {
    if (destination_ != nullptr)
        destination_->begin_object();
    else
        begin(true);
}

void writer::end_object() {
    if (destination_ != nullptr)
        destination_->end_object();
    else
        end();
}

void writer::begin_array() {
    if (destination_ != nullptr)
        destination_->begin_array();
    else
        begin(false);
}

void writer::end_array() {
    if (destination_ != nullptr)
        destination_->end_array();
    else
        end();
}

void writer::name(std::string_view key) {
    if (destination_ != nullptr)
        destination_->name(key);
    else {
        separator();
        primitives_->text(key);
        ++*bytes_;
    }
}

void writer::base64_value(byte_span bytes) {
    if (destination_ != nullptr)
        destination_->base64_value(bytes);
    else {
        before_value();
        *bytes_ += 2 + 4 * ((bytes.size() + 2) / 3);
    }
}

} // namespace khaoz::worlddata::map::patch_wire
