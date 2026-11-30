function(khaoz_stb_exact_png_image_data original generated_dir)
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${original}")
    file(READ "${original}" source)
    string(REPLACE "\r\n" "\n" source "${source}")

    set(unpatched [=[            if (ioff + c.length > idata_limit) {
               stbi__uint32 idata_limit_old = idata_limit;
               stbi_uc *p;
               if (idata_limit == 0) idata_limit = c.length > 4096 ? c.length : 4096;
               while (ioff + c.length > idata_limit) {
                  if (idata_limit > INT_MAX/2) return stbi__err("IDAT size limit", "Too much image data");
                  idata_limit *= 2;
               }
               STBI_NOTUSED(idata_limit_old);
               p = (stbi_uc *) STBI_REALLOC_SIZED(z->idata, idata_limit_old, idata_limit); if (p == NULL) return stbi__err("outofmem", "Out of memory");
               z->idata = p;
            }]=])
    set(patched [=[            if (idata_limit == 0) {
               const stbi_uc *first_chunk = s->img_buffer - 8;
               idata_limit = ::khaoz::image::png_image_data_size(std::span(first_chunk,
                   static_cast<size_t>(s->img_buffer_end - first_chunk)));
               if (idata_limit == 0) return stbi__err("invalid IDAT", "Corrupt PNG");
               z->idata = (stbi_uc *) STBI_MALLOC(idata_limit);
               if (z->idata == NULL) return stbi__err("outofmem", "Out of memory");
            }
            if (ioff + c.length > idata_limit) return stbi__err("too much IDAT", "Corrupt PNG");]=])
    string(FIND "${source}" "${unpatched}" first)
    string(FIND "${source}" "${unpatched}" last REVERSE)
    if(first LESS 0 OR NOT first EQUAL last)
        message(FATAL_ERROR "The exact PNG IDAT allocation patch does not apply to this stb revision")
    endif()
    string(REPLACE "${unpatched}" "${patched}" source "${source}")
    file(CONFIGURE OUTPUT "${generated_dir}/stb_image.h" CONTENT "@source@" @ONLY)
endfunction()
