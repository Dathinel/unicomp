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
#define UO_API_VERSION 1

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

/* Solo para las pruebas de contención: provoca un acceso indebido dentro de la DLL. */
UO_API int uo_debug_crash(void);

#ifdef __cplusplus
}
#endif

#endif
