// SPDX-License-Identifier: GPL-2.0-or-later
#include "json.h"
#include <errno.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define MAX_DEPTH 32

typedef struct chunk { struct chunk *next; size_t used, cap; char data[]; } chunk;
typedef struct { jnode node; chunk *chunks; } jroot;   // la raíz guarda la lista de bloques

typedef struct {
    const unsigned char *p, *end;
    chunk *chunks;
    char *err; size_t errn;
} parser;

static void *alloc(parser *ps, size_t n) {
    n = (n + 15) & ~(size_t)15;
    chunk *c = ps->chunks;
    if (!c || c->cap - c->used < n) {
        size_t cap = n > 16384 ? n : 16384;
        c = malloc(sizeof(chunk) + cap);
        if (!c) return NULL;
        c->next = ps->chunks; c->used = 0; c->cap = cap; ps->chunks = c;
    }
    void *r = c->data + c->used;
    c->used += n;
    memset(r, 0, n);
    return r;
}

static int fail(parser *ps, const char *m) {
    if (ps->err && !ps->err[0]) snprintf(ps->err, ps->errn, "%s", m);
    return 0;
}

// Largo de la secuencia UTF-8 válida (RFC 3629: sin sobrelargos ni sustitutos, hasta U+10FFFF) en s, o 0.
static size_t utf8_seq(const unsigned char *s, size_t n) {
    unsigned c = s[0], cp;
    size_t k;
    if (c < 0x80) return 1;
    if (c >= 0xC2 && c <= 0xDF) { k = 1; cp = c & 0x1F; }
    else if (c >= 0xE0 && c <= 0xEF) { k = 2; cp = c & 0x0F; }
    else if (c >= 0xF0 && c <= 0xF4) { k = 3; cp = c & 0x07; }
    else return 0;
    if (k >= n) return 0;
    for (size_t j = 1; j <= k; j++) {
        if ((s[j] & 0xC0) != 0x80) return 0;
        cp = (cp << 6) | (s[j] & 0x3F);
    }
    if ((k == 2 && cp < 0x800) || (k == 3 && (cp < 0x10000 || cp > 0x10FFFF)) || (cp >= 0xD800 && cp <= 0xDFFF)) return 0;
    return k + 1;
}

static int utf8_valid(const unsigned char *s, size_t n) {
    for (size_t i = 0, k; i < n; i += k) if (!(k = utf8_seq(s + i, n - i))) return 0;
    return 1;
}

static void ws(parser *ps) { while (ps->p < ps->end && (*ps->p == ' ' || *ps->p == '\t' || *ps->p == '\n' || *ps->p == '\r')) ps->p++; }

static int hex4(parser *ps, unsigned *v) {
    if (ps->end - ps->p < 4) return 0;
    *v = 0;
    for (int i = 0; i < 4; i++) {
        unsigned c = ps->p[i], d;
        if (c >= '0' && c <= '9') d = c - '0';
        else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
        else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
        else return 0;
        *v = (*v << 4) | d;
    }
    ps->p += 4;
    return 1;
}

static char *put_utf8(char *o, unsigned cp) {
    if (cp < 0x80) *o++ = (char)cp;
    else if (cp < 0x800) { *o++ = (char)(0xC0 | (cp >> 6)); *o++ = (char)(0x80 | (cp & 0x3F)); }
    else if (cp < 0x10000) { *o++ = (char)(0xE0 | (cp >> 12)); *o++ = (char)(0x80 | ((cp >> 6) & 0x3F)); *o++ = (char)(0x80 | (cp & 0x3F)); }
    else { *o++ = (char)(0xF0 | (cp >> 18)); *o++ = (char)(0x80 | ((cp >> 12) & 0x3F)); *o++ = (char)(0x80 | ((cp >> 6) & 0x3F)); *o++ = (char)(0x80 | (cp & 0x3F)); }
    return o;
}

// Cadena: p apunta a la comilla de apertura.
static int string(parser *ps, const char **out, size_t *len, size_t *u16) {
    ps->p++;
    const unsigned char *start = ps->p;
    while (ps->p < ps->end && *ps->p != '"') { if (*ps->p == '\\') ps->p++; ps->p++; }
    if (ps->p >= ps->end) return fail(ps, "cadena sin cerrar");
    size_t raw = (size_t)(ps->p - start);
    char *o = alloc(ps, raw + 1), *o0 = o;
    if (!o) return fail(ps, "sin memoria");
    size_t units = 0;
    for (const unsigned char *q = start; q < ps->p;) {
        unsigned c = *q;
        if (c < 0x20) return fail(ps, "carácter de control en una cadena");
        if (c != '\\') {
            size_t k = c < 0x80 ? 1 : c < 0xE0 ? 2 : c < 0xF0 ? 3 : 4;
            memcpy(o, q, k); o += k; q += k; units += k == 4 ? 2 : 1;
            continue;
        }
        q++;
        switch (*q) {
        case '"': *o++ = '"'; break;
        case '\\': *o++ = '\\'; break;
        case '/': *o++ = '/'; break;
        case 'b': *o++ = '\b'; break;
        case 'f': *o++ = '\f'; break;
        case 'n': *o++ = '\n'; break;
        case 'r': *o++ = '\r'; break;
        case 't': *o++ = '\t'; break;
        case 'u': {
            parser sub = *ps; sub.p = q + 1;
            unsigned v, w;
            if (!hex4(&sub, &v)) return fail(ps, "escape \\u inválido");
            q = sub.p;
            if (v >= 0xD800 && v <= 0xDBFF) {
                if (sub.end - q < 6 || q[0] != '\\' || q[1] != 'u') return fail(ps, "sustituto UTF-16 suelto");
                sub.p = q + 2;
                if (!hex4(&sub, &w) || w < 0xDC00 || w > 0xDFFF) return fail(ps, "sustituto UTF-16 suelto");
                q = sub.p;
                v = 0x10000 + ((v - 0xD800) << 10) + (w - 0xDC00);
                units += 2;
            } else if (v >= 0xDC00 && v <= 0xDFFF) {
                return fail(ps, "sustituto UTF-16 suelto");
            } else units++;
            o = put_utf8(o, v);
            continue;
        }
        default: return fail(ps, "escape inválido");
        }
        units++;
        q++;
    }
    *o = 0;
    ps->p++;
    *out = o0; *len = (size_t)(o - o0); *u16 = units;
    return 1;
}

static int value(parser *ps, jnode *n, int depth);

static int number(parser *ps, jnode *n) {
    const unsigned char *s = ps->p;
    int frac = 0;
    if (ps->p < ps->end && *ps->p == '-') ps->p++;
    if (ps->p >= ps->end) return fail(ps, "número inválido");
    if (*ps->p == '0') ps->p++;
    else if (*ps->p >= '1' && *ps->p <= '9') while (ps->p < ps->end && *ps->p >= '0' && *ps->p <= '9') ps->p++;
    else return fail(ps, "número inválido");
    if (ps->p < ps->end && *ps->p == '.') {
        frac = 1; ps->p++;
        if (ps->p >= ps->end || *ps->p < '0' || *ps->p > '9') return fail(ps, "número inválido");
        while (ps->p < ps->end && *ps->p >= '0' && *ps->p <= '9') ps->p++;
    }
    if (ps->p < ps->end && (*ps->p == 'e' || *ps->p == 'E')) {
        frac = 1; ps->p++;
        if (ps->p < ps->end && (*ps->p == '+' || *ps->p == '-')) ps->p++;
        if (ps->p >= ps->end || *ps->p < '0' || *ps->p > '9') return fail(ps, "número inválido");
        while (ps->p < ps->end && *ps->p >= '0' && *ps->p <= '9') ps->p++;
    }
    char tmp[64];
    size_t k = (size_t)(ps->p - s);
    if (k >= sizeof tmp) { n->type = J_NUMBER; n->num = HUGE_VAL; return 1; }   // fuera de rango para cualquier campo
    memcpy(tmp, s, k); tmp[k] = 0;
    n->type = J_NUMBER;
    n->num = strtod(tmp, NULL);
    if (!frac) {
        char *e; errno = 0;
        long long v = strtoll(tmp, &e, 10);
        if (!errno) { n->is_int = 1; n->i64 = v; }
    }
    return 1;
}

static int lit(parser *ps, const char *w) {
    size_t k = strlen(w);
    if ((size_t)(ps->end - ps->p) < k || memcmp(ps->p, w, k)) return fail(ps, "valor inválido");
    ps->p += k;
    return 1;
}

static int value(parser *ps, jnode *n, int depth) {
    if (depth > MAX_DEPTH) return fail(ps, "más de 32 niveles");
    ws(ps);
    if (ps->p >= ps->end) return fail(ps, "falta un valor");
    switch (*ps->p) {
    case '{': case '[': {
        int obj = *ps->p == '{';
        n->type = obj ? J_OBJECT : J_ARRAY;
        ps->p++; ws(ps);
        jnode **tail = &n->child;
        if (ps->p < ps->end && *ps->p == (obj ? '}' : ']')) { ps->p++; return 1; }
        for (;;) {
            jnode *c = alloc(ps, sizeof(jnode));
            if (!c) return fail(ps, "sin memoria");
            if (obj) {
                ws(ps);
                if (ps->p >= ps->end || *ps->p != '"') return fail(ps, "falta el nombre de un campo");
                size_t l, u;
                if (!string(ps, &c->key, &l, &u)) return 0;
                if (strlen(c->key) != l) return fail(ps, "nombre de campo con \\u0000");
                ws(ps);
                if (ps->p >= ps->end || *ps->p != ':') return fail(ps, "falta «:»");
                ps->p++;
            }
            if (!value(ps, c, depth + 1)) return 0;
            *tail = c; tail = &c->next;
            ws(ps);
            if (ps->p < ps->end && *ps->p == ',') { ps->p++; continue; }
            if (ps->p < ps->end && *ps->p == (obj ? '}' : ']')) { ps->p++; return 1; }
            return fail(ps, obj ? "falta «}»" : "falta «]»");
        }
    }
    case '"': n->type = J_STRING; return string(ps, &n->str, &n->len, &n->utf16);
    case 't': n->type = J_TRUE; return lit(ps, "true");
    case 'f': n->type = J_FALSE; return lit(ps, "false");
    case 'n': n->type = J_NULL; return lit(ps, "null");
    default: return number(ps, n);
    }
}

jnode *json_parse(const char *buf, size_t n, char *err, size_t errn) {
    if (err && errn) err[0] = 0;
    parser ps = { (const unsigned char *)buf, (const unsigned char *)buf + n, NULL, err, errn };
    if (!utf8_valid(ps.p, n)) { fail(&ps, "UTF-8 inválido"); return NULL; }
    jroot *r = alloc(&ps, sizeof(jroot));
    if (!r) return NULL;
    int ok = value(&ps, &r->node, 1);
    ws(&ps);
    if (ok && ps.p != ps.end) ok = fail(&ps, "sobra texto tras el JSON");
    if (!ok) {
        for (chunk *c = ps.chunks, *x; c; c = x) { x = c->next; free(c); }
        return NULL;
    }
    r->chunks = ps.chunks;
    return &r->node;
}

void json_free(jnode *root) {
    if (!root) return;
    for (chunk *c = ((jroot *)root)->chunks, *x; c; c = x) { x = c->next; free(c); }
}

const jnode *json_get(const jnode *obj, const char *key) {
    if (!obj || obj->type != J_OBJECT) return NULL;
    const jnode *found = NULL;
    for (const jnode *c = obj->child; c; c = c->next) if (!strcmp(c->key, key)) found = c;   // el último gana, como .NET
    return found;
}

// Identificador de Rodaje: 1-64 de [a-z0-9.-], sin empezar ni terminar con «.» o «-» y sin dos seguidos.
int json_is_identifier(const char *s) {
    size_t n = strlen(s);
    if (n < 1 || n > 64) return 0;
    for (size_t i = 0; i < n; i++) {
        char c = s[i];
        int sep = c == '.' || c == '-';
        if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || sep)) return 0;
        if (sep && (i == 0 || i == n - 1 || s[i - 1] == '.' || s[i - 1] == '-')) return 0;
    }
    return 1;
}

int json_quote(char *out, size_t cap, const char *s) {
    size_t o = 0;
    if (cap < 3) return -1;
    out[o++] = '"';
    size_t n = strlen(s);
    for (const unsigned char *p = (const unsigned char *)s; *p; p++) {
        char tmp[8]; const char *e = NULL;
        size_t q = utf8_seq(p, n - (size_t)(p - (const unsigned char *)s));
        if (q > 1) {   // letra no ASCII válida: tal cual
            if (o + q + 2 > cap) return -1;
            memcpy(out + o, p, q); o += q; p += q - 1;
            continue;
        }
        if (q == 0) { e = "?"; }   // byte que no es UTF-8 (p. ej. un mensaje de Windows en ANSI)
        switch (*p) {
        case '"': e = "\\\""; break;
        case '\\': e = "\\\\"; break;
        case '\n': e = "\\n"; break;
        case '\r': e = "\\r"; break;
        case '\t': e = "\\t"; break;
        default:
            if (*p < 0x20) { snprintf(tmp, sizeof tmp, "\\u%04x", *p); e = tmp; }
        }
        size_t k = e ? strlen(e) : 1;
        if (o + k + 2 > cap) return -1;
        if (e) memcpy(out + o, e, k); else out[o] = (char)*p;
        o += k;
    }
    out[o++] = '"';
    out[o] = 0;
    return (int)o;
}
