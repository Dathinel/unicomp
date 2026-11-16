// SPDX-License-Identifier: GPL-2.0-or-later
// Lector de JSON propio del módulo, solo para los mensajes del protocolo de módulos v1 de Rodaje:
// UTF-8 estricto, sustitutos UTF-16 sueltos rechazados, 32 niveles como mucho.
#pragma once
#include <stddef.h>
#include <stdint.h>

typedef enum { J_NULL, J_FALSE, J_TRUE, J_NUMBER, J_STRING, J_ARRAY, J_OBJECT } jtype;

typedef struct jnode {
    jtype type;
    const char *str;        // J_STRING: decodificado, terminado en 0 (puede llevar \0 dentro: ver len)
    size_t len;             // bytes UTF-8 de str
    size_t utf16;           // largo en unidades UTF-16, como string.Length de .NET
    double num;             // J_NUMBER
    int is_int;             // J_NUMBER sin fracción ni exponente y dentro de int64
    int64_t i64;
    const char *key;        // en un objeto: el nombre del campo
    struct jnode *child, *next;
} jnode;

// Analiza buf[0..n). Devuelve la raíz (todo en un solo bloque) o NULL con err rellenado; se libera con json_free.
jnode *json_parse(const char *buf, size_t n, char *err, size_t errn);
void json_free(jnode *root);
const jnode *json_get(const jnode *obj, const char *key);
int json_is_identifier(const char *s);
// Escribe s como cadena JSON (con comillas) en out; devuelve los bytes escritos o -1 si no cabe.
int json_quote(char *out, size_t cap, const char *s);
