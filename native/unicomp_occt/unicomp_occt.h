// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

/*
 * unicomp_occt: API en C del kernel B-rep de Unicomp sobre Open CASCADE (diseno-cad.md §2.3).
 *
 * Reglas de la API:
 *  - Toda función devuelve un código UO_* (0 = bien). El mensaje del último fallo de este hilo se lee con uo_last_error.
 *  - Una forma es un asa int64 que se libera con uo_shape_free; las operaciones nunca modifican sus entradas.
 *  - Los índices de subformas (caras, aristas...) empiezan en 1 y siguen el orden de TopExp::MapShapes sobre la forma.
 *  - Las excepciones de OCCT, los accesos indebidos (SEH) y la falta de memoria se convierten en códigos; nada cruza la frontera.
 *  - Unidades: milímetros y radianes. Las rutas van en UTF-8.
 *  - Formas distintas pueden usarse a la vez desde hilos distintos; una misma forma, no.
 */
#ifndef UNICOMP_OCCT_H
#define UNICOMP_OCCT_H

#include <stdint.h>

#ifdef UNICOMP_OCCT_BUILD
#define UO_API __declspec(dllexport)
#else
#define UO_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Versión de esta API; sube al cambiar cualquier firma. */
#define UO_API_VERSION 6

enum uo_status
{
  UO_OK = 0,
  UO_INVALID_ARGUMENT = 1, /* asa nula, índice fuera de rango, medida no positiva... */
  UO_OPERATION_FAILED = 2, /* OCCT no pudo hacer la operación (radio que no cabe, perfil abierto...) */
  UO_INVALID_RESULT = 3,   /* OCCT terminó, pero el sólido que dio no es válido o está vacío */
  UO_IO_ERROR = 4,         /* no se pudo leer o escribir el archivo */
  UO_OUT_OF_MEMORY = 5,
  UO_CRASH = 6,            /* acceso indebido u otra excepción del sistema dentro de OCCT, contenida */
  UO_BUFFER_TOO_SMALL = 7,
  UO_UNKNOWN = 99
};

enum uo_kind { UO_SOLID = 0, UO_FACE = 1, UO_EDGE = 2, UO_VERTEX = 3, UO_SHELL = 4, UO_WIRE = 5 };
enum uo_boolean_op { UO_FUSE = 0, UO_CUT = 1, UO_COMMON = 2 };
enum uo_step_schema { UO_STEP_AP214 = 0, UO_STEP_AP242 = 1 };

/* Información */
UO_API int uo_api_version(void);
UO_API int uo_occt_version(char* buffer, int capacity);            /* "8.0.1" */
UO_API int uo_last_error(char* buffer, int capacity, int* length); /* UTF-8, del hilo que llama */

/* Ciclo de vida */
UO_API void uo_shape_free(int64_t shape);
UO_API int uo_shape_copy(int64_t shape, int64_t* result); /* copia profunda, para pasarla a otro hilo */

/* Primitivas */
UO_API int uo_make_box(double x, double y, double z, double dx, double dy, double dz, int64_t* result);
UO_API int uo_make_cylinder(double px, double py, double pz, double ax, double ay, double az, double radius, double height, int64_t* result);
UO_API int uo_make_sphere(double cx, double cy, double cz, double radius, int64_t* result);
/* Cara plana de un polígono cerrado: xyz con 3·count valores, count ≥ 3. */
UO_API int uo_make_polygon_face(const double* xyz, int count, int64_t* result);

/* Operaciones */
UO_API int uo_boolean(int op, int64_t a, int64_t b, int64_t* result);
UO_API int uo_prism(int64_t profile, double dx, double dy, double dz, int64_t* result);
UO_API int uo_revolve(int64_t profile, double px, double py, double pz, double ax, double ay, double az, double angle, int64_t* result);
UO_API int uo_fillet(int64_t shape, const int* edges, int count, double radius, int64_t* result);
UO_API int uo_chamfer(int64_t shape, const int* edges, int count, double distance, int64_t* result);
/* Vaciado: quita las caras dadas y deja paredes de espesor `thickness` hacia dentro. */
UO_API int uo_shell(int64_t shape, const int* faces, int count, double thickness, int64_t* result);
/* Matriz 3x4 por filas (rotación y traslación). */
UO_API int uo_transform(int64_t shape, const double* matrix12, int64_t* result);

/* Consultas */
UO_API int uo_count(int64_t shape, int kind, int* count);
UO_API int uo_bounds(int64_t shape, double* box6);                        /* xmin ymin zmin xmax ymax zmax */
UO_API int uo_subshape_bounds(int64_t shape, int kind, int index, double* box6);
UO_API int uo_is_valid(int64_t shape, int* valid);
/* volumen, área, centro de masas (3) e inercia por unidad de densidad respecto al centro: Ixx Iyy Izz Ixy Ixz Iyz. */
UO_API int uo_mass_properties(int64_t shape, double* values11);

/* Teselación para el visor: vértices por cara (posición y normal), triángulos en sentido antihorario visto desde fuera. */
UO_API int uo_mesh_create(int64_t shape, double linear_deflection, double angular_deflection, int64_t* mesh, int* vertex_count, int* triangle_count);
UO_API int uo_mesh_read(int64_t mesh, float* positions, float* normals, int* indices, int* triangle_faces);
UO_API void uo_mesh_free(int64_t mesh);

/* STEP */
UO_API int uo_step_write(int64_t shape, const char* path_utf8, int schema);
UO_API int uo_step_read(const char* path_utf8, int64_t* result);


/* ---- API 2: la pieza paramétrica (ronda C2, diseno-cad.md §4) ---- */

/* Historial de una operación (para los nombres topológicos, §4.3). Se libera con uo_history_free.
   Las operaciones *2 lo dan si `history` no es nulo. */
UO_API void uo_history_free(int64_t history);
/* La subforma (kind, index) de `input` en `output`: relation 0 sigue igual, 1 modificada, 2 borrada, 3 sin rastro.
   out recibe los índices (del mismo tipo) en output. */
UO_API int uo_history_modified(int64_t history, int64_t input, int kind, int index, int64_t output, int* relation, int* out, int capacity, int* count);
/* Las subformas de tipo out_kind de `output` generadas a partir de (kind, index) de `input`. */
UO_API int uo_history_generated(int64_t history, int64_t input, int kind, int index, int64_t output, int out_kind, int* out, int capacity, int* count);
/* Las tapas de una extrusión o revolución: which 0 la inicial, 1 la final (caras de output). */
UO_API int uo_history_caps(int64_t history, int64_t output, int which, int* out, int capacity, int* count);

UO_API int uo_boolean2(int op, int64_t a, int64_t b, int64_t* result, int64_t* history);
UO_API int uo_prism2(int64_t profile, double dx, double dy, double dz, int64_t* result, int64_t* history);
UO_API int uo_revolve2(int64_t profile, double px, double py, double pz, double ax, double ay, double az, double angle, int64_t* result, int64_t* history);
/* Redondeo de radio r1 a r2 a lo largo de la arista (r2 = r1: constante). */
UO_API int uo_fillet2(int64_t shape, const int* edges, int count, double r1, double r2, int64_t* result, int64_t* history);
/* Chaflán: mode 0 a distancia d1; 1 por dos distancias (d1 sobre la primera cara de la arista, d2 sobre la otra); 2 distancia d1 y ángulo d2 (rad). */
UO_API int uo_chamfer2(int64_t shape, const int* edges, int count, int mode, double d1, double d2, int64_t* result, int64_t* history);
/* Vaciado: thickness > 0 hacia dentro, < 0 hacia fuera; face_thickness da otro espesor a algunas caras. */
UO_API int uo_shell2(int64_t shape, const int* faces, int count, double thickness, const int* face_index, const double* face_thickness, int face_count, int64_t* result, int64_t* history);
/* Ángulo de salida de las caras dadas respecto a la dirección de desmoldeo y el plano neutro (punto y normal). */
UO_API int uo_draft(int64_t shape, const int* faces, int count, double dx, double dy, double dz, double angle, double px, double py, double pz, double nx, double ny, double nz, int64_t* result, int64_t* history);
/* Simetría respecto al plano (punto y normal). Conserva el orden de las subformas. */
UO_API int uo_mirror(int64_t shape, double px, double py, double pz, double nx, double ny, double nz, int64_t* result);
/* Perfil plano para extruir o revolucionar. frame: origen, eje x y normal (9 valores). Cada tramo son 7 valores
   [tipo, ...]: 0 línea x1 y1 x2 y2; 1 arco antihorario x1 y1 x2 y2 cx cy; 2 circunferencia cx cy r. loop_sizes da cuántos
   tramos lleva cada lazo (en orden y unidos extremo con extremo); loop_parents, -1 si es exterior o el lazo exterior que
   lo contiene si es un agujero. seg_edges recibe la arista (índice en el resultado) de cada tramo. */
UO_API int uo_make_profile(const double* frame9, const double* segments, int segment_count, const int* loop_sizes, const int* loop_parents, int loop_count, int64_t* result, int* seg_edges);
/* Compuesto de varias formas (se copian). */
UO_API int uo_compound(const int64_t* shapes, int count, int64_t* result);
/* La subforma (kind, index) como forma propia. */
UO_API int uo_subshape(int64_t shape, int kind, int index, int64_t* result);

/* Consultas de geometría.
   uo_face_info, 16 valores: tipo de superficie (GeomAbs: 0 plano, 1 cilindro, 2 cono, 3 esfera, 4 toro, otros), área,
   centroide (3), normal en el centroide según la orientación de la cara (3), origen del plano o punto del eje (3),
   normal del plano o dirección del eje (3), radio (o semiángulo del cono), 0.
   uo_edge_info, 20 valores: tipo de curva (GeomAbs: 0 recta, 1 circunferencia, otros), longitud, punto medio (3), inicio (3),
   fin (3), centro de la circunferencia (3), dirección de la recta o eje de la circunferencia (3), radio, cerrada, degenerada. */
UO_API int uo_face_info(int64_t shape, int index, double* out16);
UO_API int uo_edge_info(int64_t shape, int index, double* out20);
/* Subformas de other_kind dentro de (kind, index) o, si other_kind es mayor, las que la contienen. */
UO_API int uo_adjacent(int64_t shape, int kind, int index, int other_kind, int* out, int capacity, int* count);
/* 0 dentro, 1 fuera, 2 en el borde. */
UO_API int uo_classify(int64_t shape, double x, double y, double z, int* state);
/* Cortes de la recta origen + t·dirección (t > 0) con las caras, ordenados por t. */
UO_API int uo_ray(int64_t shape, double ox, double oy, double oz, double dx, double dy, double dz, int* faces, double* params, int capacity, int* count);
/* Semiespacio limitado por la superficie de la cara (extendida `extent` mm) del lado del punto de referencia. */
UO_API int uo_halfspace_face(int64_t shape, int face, double rx, double ry, double rz, double extent, int64_t* result);
/* Semiespacio limitado por el plano (punto y normal), del lado contrario a la normal. */
UO_API int uo_halfspace_plane(double px, double py, double pz, double nx, double ny, double nz, int64_t* result);
/* Sección exacta por un plano: las caras de la forma en ese plano, con sus agujeros. */
UO_API int uo_section(int64_t shape, double px, double py, double pz, double nx, double ny, double nz, int64_t* result);
/* Área, centroide (3) y momentos de segundo orden respecto al centroide (Ixx Iyy Izz Ixy Ixz Iyz) de las caras. */
UO_API int uo_surface_properties(int64_t shape, double* values10);
/* Distancia mínima entre dos subformas (index 0 = la forma entera): distancia y los dos puntos (7 valores). */
UO_API int uo_distance(int64_t a, int kind_a, int index_a, int64_t b, int kind_b, int index_b, double* out7);

/* Caché: la forma en el formato BRep de OCCT. */
UO_API int uo_brep_save(int64_t shape, int64_t* blob, int* size);
UO_API int uo_blob_read(int64_t blob, unsigned char* buffer);
UO_API void uo_blob_free(int64_t blob);
UO_API int uo_brep_load(const unsigned char* data, int size, int64_t* result);

/* ---- API 3: operaciones avanzadas (ronda C3) ---- */

/* Trayectoria plana abierta o cerrada: tramos como en uo_make_profile, unidos en orden; seg_edges da la arista de cada uno. */
UO_API int uo_make_path(const double* frame9, const double* segments, int segment_count, int64_t* result, int* seg_edges);
/* Un alambre con las aristas dadas (compuesto, alambre o arista), en cualquier orden, si forman una sola cadena. */
UO_API int uo_make_wire(int64_t edges, int64_t* result);
UO_API int uo_make_vertex(double x, double y, double z, int64_t* result);
/* Hélice alrededor del eje (punto y dirección) que empieza en el punto s: paso y alto en mm, conicidad en rad (0 cilíndrica),
   left != 0 a izquierdas. Una arista por vuelta. */
UO_API int uo_make_helix(double px, double py, double pz, double ax, double ay, double az, double sx, double sy, double sz, double pitch, double height, double taper, int left, int64_t* result);
/* Barrido del lazo exterior de la cara (o del lazo) por la trayectoria, sin moverlo. Abierta: empieza por el extremo más
   cercano al perfil, que tiene que estar en su plano (si no, UO_INVALID_ARGUMENT); cerrada: por el punto más cercano al centro
   del perfil (partiendo ahí la arista). mode 0 sigue la trayectoria (Frenet corregido), 1 binormal fija (bx by bz; para
   hélices), 2 Frenet. transition 0 transformada, 1 esquina redonda, 2 en ángulo recto. end_scale escala el perfil
   linealmente hasta el final (1: constante). API 4: guide (alambre o arista; 0 sin guía) es una espina auxiliar que orienta el
   perfil (contact 0, manda sobre mode) o lo escala con su distancia a la trayectoria para que vaya por su borde (contact 1, sin
   end_scale; la orientación sigue siendo la de mode); twist (rad) gira el perfil a lo largo del recorrido y manda sobre mode.
   Las tapas salen en uo_history_caps. */
UO_API int uo_sweep(int64_t profile, int64_t path, int mode, double bx, double by, double bz, int transition, double end_scale, int64_t guide, int contact, double twist, int64_t* result, int64_t* history);
/* Recubrimiento sólido por las secciones (caras, lazos o puntos; un punto solo al principio o al final); ruled != 0 reglado. */
UO_API int uo_loft(const int64_t* sections, int count, int ruled, int64_t* result, int64_t* history);

/* ---- API 5: planos (ronda M3, diseno-mecanica.md §7.2) ---- */

/* Vista con líneas ocultas exactas (HLRBRep_Algo). El observador mira en la dirección (dx, dy, dz); (xx, xy, xz) es el eje x
   del papel (se ortogonaliza). blob recibe `count` doubles, uo_blob_read los copia (8·count bytes) y uo_blob_free los suelta.
   Cada tramo es [visible, tipo, n, n valores] en mm del papel (x a la derecha, y arriba):
   tipo 0 recta x1 y1 x2 y2; 1 arco antihorario cx cy r a0 a1 (rad, a1 > a0; circunferencia si a1 − a0 = 2π);
   2 curva aplanada con flecha ≤ deflection, x y por punto. Salen las aristas vivas y los contornos aparentes;
   las aristas tangentes (de redondeos) no, como en ISO 128-30. */
UO_API int uo_hlr(int64_t shape, double dx, double dy, double dz, double xx, double xy, double xz, double deflection, int64_t* blob, int* count);

/* ---- API 6: intercambio con nombres, colores y ensamblaje (ronda C8, diseno-cad.md §7) ---- */

/* Documento de intercambio (XCAF de OCCT): un árbol de nodos con nombre, color, material y ubicación. Los colores van como
   0xRRGGBB (los valores del archivo, sin corrección de gamma) y -1 es «sin color»; las ubicaciones, matriz 3x4 por filas relativa
   al padre, en mm. Se libera con uo_xdoc_free. Leer y escribir van de uno en uno (estado global de STEP). */
UO_API int uo_xdoc_new(int64_t* doc);
UO_API void uo_xdoc_free(int64_t doc);
/* Lee un STEP (AP203, AP214 o AP242) con su ensamblaje, nombres, colores y materiales, pasado a mm. count: cuántos nodos. */
UO_API int uo_xdoc_read_step(const char* path_utf8, int64_t* doc, int* count);
/* Nodo index (0..count-1, el padre antes que sus hijos): parent (-1 raíz), prototype (el primer nodo que usa la misma pieza o
   subensamblaje: dos tornillos iguales dan el mismo), kind (0 ensamblaje, 1 pieza), color (el de la instancia o, si no tiene, el
   de su pieza) y su ubicación respecto al padre. */
UO_API int uo_xdoc_node(int64_t doc, int index, int* parent, int* prototype, int* kind, int* color, double* matrix12);
/* Nombre UTF-8 del nodo: which 0 el de la instancia, 1 el de la pieza o subensamblaje a la que remite. */
UO_API int uo_xdoc_name(int64_t doc, int index, int which, char* buffer, int capacity, int* length);
/* Material de la pieza del nodo: nombre UTF-8 (vacío si no tiene) y densidad tal como venga en el archivo (0 si no). */
UO_API int uo_xdoc_material(int64_t doc, int index, char* buffer, int capacity, int* length, double* density);
/* La forma de un nodo pieza, en su propio marco (sin la ubicación). */
UO_API int uo_xdoc_shape(int64_t doc, int index, int64_t* result);
/* Color de cada cara de la forma del nodo (orden de TopExp::MapShapes): el de la cara o, si no, el de su sólido o cáscara; -1 sin color.
   Con capacity menor que las caras solo da count. */
UO_API int uo_xdoc_face_colors(int64_t doc, int index, int* colors, int capacity, int* count);
/* Añade un nodo bajo parent (-1: en la raíz): shape 0 es un subensamblaje vacío; la misma forma (la misma asa) añadida dos veces
   es la misma pieza con dos instancias. matrix12 nulo es la identidad. index recibe el nodo nuevo. */
UO_API int uo_xdoc_add(int64_t doc, int parent, int64_t shape, const char* name_utf8, int color, const double* matrix12, int* index);
/* Color de la cara face (desde 1, orden de MapShapes) de la pieza del nodo. */
UO_API int uo_xdoc_face_color(int64_t doc, int index, int face, int color);
/* Material de la pieza del nodo: nombre y densidad en g/cm³. */
UO_API int uo_xdoc_set_material(int64_t doc, int index, const char* name_utf8, double density);
/* Escribe el documento en STEP (uo_step_schema) en mm, con nombres, colores y materiales. */
UO_API int uo_xdoc_write_step(int64_t doc, const char* path_utf8, int schema);
/* Forma de una malla de triángulos (xyz con 3·vertex_count valores, índices desde 0): mode 0 sólido facetado (una cara plana por
   triángulo, aristas compartidas; vale en AP214), 1 cara teselada sin B-rep (ligera; en STEP solo la escribe el AP242). */
UO_API int uo_make_mesh_shape(const double* xyz, int vertex_count, const int* triangles, int triangle_count, int mode, int64_t* result);

/* Solo para las pruebas de contención: provoca un acceso indebido dentro de la DLL. */
UO_API int uo_debug_crash(void);

#ifdef __cplusplus
}
#endif

#endif
