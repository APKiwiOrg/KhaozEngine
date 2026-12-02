function(khaoz_stb_patch_png_prefix)
    set(state [=[   int   z_expandable;]=])
    khaoz_stb_replace("${state}" "${state}
   int   z_output_prefix;" "PNG prefix state")

    set(unpatched [=[   a->z_expandable = exp;]=])
    set(patched [=[   a->z_expandable = exp == 1;
   a->z_output_prefix = exp == STBI__ZLIB_PNG_PREFIX;]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix mode")

    set(unpatched [=[static int stbi__do_zlib(stbi__zbuf *a, char *obuf, int olen, int exp, int parse_header)]=])
    set(patched "#define STBI__ZLIB_PNG_PREFIX 2\n${unpatched}")
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix mode declaration")

    set(unpatched [=[   for(;;) {
      int z = stbi__zhuffman_decode(a, &a->z_length);]=])
    set(patched [=[   for(;;) {
      if (a->z_output_prefix && zout == a->zout_end) {
         a->zout = zout;
         if (a->hit_zeof_once && a->num_bits < 16)
            return stbi__err("unexpected end", "Corrupt PNG");
         return 1;
      }
      int z = stbi__zhuffman_decode(a, &a->z_length);]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix Huffman exit")

    set(unpatched [=[         if (len > a->zout_end - zout) {
            if (!stbi__zexpand(a, zout, len)) return 0;
            zout = a->zout;
         }]=])
    set(patched [=[         if (len > a->zout_end - zout) {
            if (a->z_output_prefix) {
               len = (int)(a->zout_end - zout);
            } else {
               if (!stbi__zexpand(a, zout, len)) return 0;
               zout = a->zout;
            }
         }]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix match length")

    set(unpatched [=[   if (a->zbuffer + len > a->zbuffer_end) return stbi__err("read past buffer","Corrupt PNG");
   if (a->zout + len > a->zout_end)
      if (!stbi__zexpand(a, a->zout, len)) return 0;]=])
    set(patched [=[   if (a->z_output_prefix && len > a->zout_end - a->zout)
      len = (int)(a->zout_end - a->zout);
   if (len > a->zbuffer_end - a->zbuffer) return stbi__err("read past buffer","Corrupt PNG");
   if (len > a->zout_end - a->zout)
      if (!stbi__zexpand(a, a->zout, len)) return 0;]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix stored length")

    set(unpatched [=[         if (!stbi__parse_huffman_block(a)) return 0;
      }
   } while (!final);]=])
    set(patched [=[         if (!stbi__parse_huffman_block(a)) return 0;
      }
   } while (!final && !(a->z_output_prefix && a->zout == a->zout_end));]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix block exit")

    set(unpatched [=[static int stbi__parse_png_file(stbi__png *z, int scan, int req_comp)]=])
    set(patched [=[static stbi_uc* stbi__zlib_decode_png_prefix(stbi_uc* input, int length, int expected)
{
   stbi__zbuf a;
   char* output = (char*)stbi__malloc(expected);
   if (output == NULL) return NULL;
   a.zbuffer = input;
   a.zbuffer_end = input + length;
   if (!stbi__do_zlib(&a, output, expected, STBI__ZLIB_PNG_PREFIX, 1)) {
      STBI_FREE(output);
      return NULL;
   }
   if (a.zout != a.zout_end) {
      STBI_FREE(output);
      return stbi__errpuc("not enough pixels", "Corrupt PNG");
   }
   return (stbi_uc*)output;
}

static int stbi__parse_png_file(stbi__png *z, int scan, int req_comp)]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG prefix inflate entry")

    set(unpatched [=[            z->expanded = (stbi_uc *) stbi_zlib_decode_malloc_guesssize_headerflag((char *) z->idata, ioff, raw_len, (int *) &raw_len, !z->is_iphone);]=])
    set(patched [=[            z->expanded = stbi__zlib_decode_png_prefix(z->idata, (int)ioff, (int)raw_len);]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "PNG exact scanline inflate")

    set(unpatched [=[         case STBI__PNG_TYPE('C','g','B','I'):
            z->is_iphone = 1;
            stbi__skip(s, c.length);
            break;]=])
    set(patched [=[         case STBI__PNG_TYPE('C','g','B','I'):
            return stbi__err("unsupported CgBI", "CgBI PNG is unsupported");]=])
    khaoz_stb_replace("${unpatched}" "${patched}" "CgBI refusal")
    set(source "${source}" PARENT_SCOPE)
endfunction()
