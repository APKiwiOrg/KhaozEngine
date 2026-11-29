file(SHA256 "${database}" digest)
file(WRITE "${header}.tmp" "#define KHAOZ_COST_DATABASE \"${digest}\"\n")
file(RENAME "${header}.tmp" "${header}")
