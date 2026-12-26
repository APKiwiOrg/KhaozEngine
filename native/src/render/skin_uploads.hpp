#pragma once

#include "deformed_skin_pass.hpp"
#include "skinned_upload.hpp"

namespace khaoz::render {

// What each skinning arm uploads for the kept skins. A frame fills the uploads of its own arm.
struct skin_uploads {
    const skinned_upload& posed;
    const deformed_skin_upload& deformed;
};

} // namespace khaoz::render
