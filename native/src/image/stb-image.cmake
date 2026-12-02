function(khaoz_stb_replace before after description)
    string(FIND "${source}" "${before}" first)
    string(FIND "${source}" "${before}" last REVERSE)
    if(first LESS 0 OR NOT first EQUAL last)
        message(FATAL_ERROR "The ${description} patch does not apply to this stb revision")
    endif()
    string(REPLACE "${before}" "${after}" source "${source}")
    set(source "${source}" PARENT_SCOPE)
endfunction()

include("${CMAKE_CURRENT_LIST_DIR}/stb-png-prefix.cmake")

function(khaoz_stb_prepare_image original generated_dir)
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
    khaoz_stb_replace("${unpatched}" "${patched}" "exact PNG IDAT allocation")

    set(unpatched [=[            // initial guess for decoded data size to avoid unnecessary reallocs
            bpl = (s->img_x * z->depth + 7) / 8; // bytes per line, per component
            raw_len = bpl * s->img_y * s->img_n /* pixels */ + s->img_y /* filter mode per row */;]=])
    set(patched [=[            raw_len = ::khaoz::image::png_inflated_size({
               s->img_x, s->img_y, static_cast<stbi__uint32>(s->img_n * z->depth), interlace != 0});
            if (raw_len == 0) return stbi__err("too large", "PNG scanline storage is too large");]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "exact PNG scanline allocation")
    khaoz_stb_replace("stbi__uint32 raw_len, bpl;" "stbi__uint32 raw_len;" "obsolete PNG row estimate")

    set(reconstruct [=[            if (!stbi__create_png_image(z, z->expanded, raw_len, s->img_out_n, z->depth, color, interlace)) return 0;]=])
    set(release [=[            STBI_FREE(z->expanded); z->expanded = NULL;]=])
    set(end_chunk [=[            // end of PNG chunk, read and skip CRC
            stbi__get32be(s);
            return 1;]=])
    khaoz_stb_replace("${release}
${end_chunk}" "${end_chunk}" "late PNG scanline release")
    khaoz_stb_replace("${reconstruct}" "${reconstruct}
${release}" "early PNG scanline release")

    set(unpatched [=[   if (j->progressive)
      stbi__jpeg_finish(j);
   return got_data;]=])
    set(patched [=[   if (j->progressive) {
      int component;
      stbi__jpeg_finish(j);
      for (component = 0; component < j->s->img_n; ++component) {
         STBI_FREE(j->img_comp[component].raw_coeff);
         j->img_comp[component].raw_coeff = NULL;
         j->img_comp[component].coeff = NULL;
      }
   }
   return got_data;]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "early JPEG coefficient release")
    khaoz_stb_patch_png_prefix()
    file(CONFIGURE OUTPUT "${generated_dir}/stb_image.h" CONTENT "@source@" @ONLY)
endfunction()
