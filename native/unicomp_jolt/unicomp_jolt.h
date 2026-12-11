// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

/*
 * unicomp_jolt: API en C del motor de física de Unicomp sobre Jolt Physics 5.7 (diseno-micros-fisica.md §5, ronda F5).
 *
 * Reglas de la API:
 *  - Toda función (salvo las de información y las de liberar) devuelve un código UJ_* (0 = bien). El mensaje del último fallo
 *    de este hilo se lee con uj_last_error.
 *  - Un mundo es un puntero opaco; dentro de él, formas, cuerpos, uniones y arrastres son índices (desde 0) que da la propia API.
 *    Un mundo se usa desde un solo hilo a la vez (el hilo del mundo de Unicomp); su JobSystem reparte el paso entre sus hilos.
 *  - Unidades del SI: metros, kilogramos, segundos, radianes, newtons. Cuaterniones en orden x, y, z, w.
 *  - Determinista: el mismo orden de llamadas da la misma traza bit a bit, con cualquier número de hilos (Jolt 5.7 con
 *    CROSS_PLATFORM_DETERMINISTIC).
 *  - Las escalas de Jolt están pensadas para el metro; el mundo se crea con las de las piezas de un montaje (milímetros):
 *    holgura de penetración 0,1 mm, contacto especulativo 1 mm, umbrales de reposo y de restitución a escala.
 */
#ifndef UNICOMP_JOLT_H
#define UNICOMP_JOLT_H

#include <stdint.h>

#ifdef UNICOMP_JOLT_BUILD
#define UJ_API __declspec(dllexport)
#else
#define UJ_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Versión de esta API; sube al cambiar cualquier firma. */
#define UJ_API_VERSION 2

enum uj_status
{
  UJ_OK = 0,
  UJ_INVALID_ARGUMENT = 1, /* puntero nulo, índice fuera de rango, número no finito, medida no positiva... */
  UJ_OPERATION_FAILED = 2, /* Jolt no pudo crear la forma o el cuerpo (casco convexo degenerado, sin sitio para más cuerpos) */
  UJ_BUFFER_TOO_SMALL = 7,
  UJ_UNKNOWN = 99
};

enum uj_motion { UJ_STATIC = 0, UJ_KINEMATIC = 1, UJ_DYNAMIC = 2 };
enum uj_motor { UJ_MOTOR_OFF = 0, UJ_MOTOR_VELOCITY = 1, UJ_MOTOR_POSITION = 2 };

typedef struct uj_world uj_world;

/* Un cuerpo nuevo. mass > 0 la fija (si no, densidad 1000 kg/m³ sobre la forma); has_com pone el centro de masa en com (marco
 * del cuerpo); has_inertia da el tensor en el centro de masa (xx, yy, zz, xy, xz, yz, marco del cuerpo); si no, el de la forma
 * escalado a la masa. material: índice en la tabla de pares (uj_world_set_pair), −1 sin material. ccd: barrido lineal contra el
 * túnel (piezas pequeñas y rápidas). */
typedef struct uj_body_desc
{
  int32_t shape;
  int32_t motion;
  float position[3];
  float rotation[4];
  float mass;
  int32_t has_com;
  float com[3];
  int32_t has_inertia;
  float inertia[6];
  float friction;
  float restitution;
  int32_t material;
  int32_t ccd;
  float linear_damping;
  float angular_damping;
} uj_body_desc;

/* Información */
UJ_API int uj_api_version(void);
UJ_API int uj_jolt_version(char* buffer, int capacity);            /* "5.7.0" */
UJ_API int uj_last_error(char* buffer, int capacity, int* length); /* UTF-8, del hilo que llama */

/* Mundo. threads: hilos del JobSystem (0 = todo en el hilo que llama). */
UJ_API int uj_world_create(int max_bodies, int threads, uj_world** world);
UJ_API void uj_world_free(uj_world* world);
UJ_API int uj_world_set_gravity(uj_world* world, float x, float y, float z);
/* Fricción y restitución del par de materiales a y b (sin orden); a falta de fila, Jolt combina las de cada cuerpo
 * (media geométrica de la fricción y la mayor restitución). */
UJ_API int uj_world_set_pair(uj_world* world, int material_a, int material_b, float friction, float restitution);
/* Un paso de dt segundos partido en collision_steps subpasos. */
UJ_API int uj_world_step(uj_world* world, float dt, int collision_steps);
UJ_API int uj_world_body_count(uj_world* world, int* count);
/* Posición (3) y giro (4) de los cuerpos 0..count−1, 7 floats cada uno. */
UJ_API int uj_world_read_poses(uj_world* world, float* poses, int count);

/* Formas (dimensiones en metros; convex_radius ≥ 0 redondea las aristas y debe caber en la forma). */
UJ_API int uj_shape_box(uj_world* world, float hx, float hy, float hz, float convex_radius, int* shape);
UJ_API int uj_shape_sphere(uj_world* world, float radius, int* shape);
UJ_API int uj_shape_cylinder(uj_world* world, float half_height, float radius, float convex_radius, int* shape); /* eje y */
UJ_API int uj_shape_convex(uj_world* world, const float* xyz, int count, float convex_radius, int* shape);
/* Malla de triángulos (solo para cuerpos estáticos o cinemáticos): xyz con 3·vertex_count, tri con 3·triangle_count índices. */
UJ_API int uj_shape_mesh(uj_world* world, const float* xyz, int vertex_count, const int* tri, int triangle_count, int* shape);
/* Varias formas en una, cada una con su posición (3) y giro (4) en el marco del compuesto. */
UJ_API int uj_shape_compound(uj_world* world, const int* shapes, const float* positions, const float* rotations, int count, int* shape);
/* Volumen (m³) y centro de masa de la forma (marco propio). */
UJ_API int uj_shape_info(uj_world* world, int shape, float* volume, float* com);

/* Cuerpos */
UJ_API int uj_body_add(uj_world* world, const uj_body_desc* desc, int* body);
UJ_API int uj_body_pose(uj_world* world, int body, float* position, float* rotation);
/* Mueve el cuerpo sin dinámica (colocarlo); lo despierta. */
UJ_API int uj_body_set_pose(uj_world* world, int body, const float* position, const float* rotation);
UJ_API int uj_body_velocity(uj_world* world, int body, float* linear, float* angular);
UJ_API int uj_body_set_velocity(uj_world* world, int body, const float* linear, const float* angular);
/* Centro de masa en el mundo, masa (kg) y si está dormido. */
UJ_API int uj_body_mass(uj_world* world, int body, float* com, float* mass, int* sleeping);
/* Fuerza (N) en point (mundo; null = en el centro de masa) y par (N·m) para el próximo paso. */
UJ_API int uj_body_add_force(uj_world* world, int body, const float* force, const float* point);
UJ_API int uj_body_add_torque(uj_world* world, int body, const float* torque);
UJ_API int uj_body_add_impulse(uj_world* world, int body, const float* impulse, const float* point);
/* Cinemático: llega a esa pose al final del próximo paso de dt segundos. */
UJ_API int uj_body_move_kinematic(uj_world* world, int body, const float* position, const float* rotation, float dt);
UJ_API int uj_body_set_ccd(uj_world* world, int body, int ccd);
/* Banda transportadora: lo que toca el cuerpo ve su superficie moverse a velocity (m/s, en el marco del cuerpo); 0 la quita. */
UJ_API int uj_body_set_surface_velocity(uj_world* world, int body, const float* velocity);
/* Los dos cuerpos dejan de chocar entre sí (los de una misma unión). */
UJ_API int uj_world_ignore_pair(uj_world* world, int body_a, int body_b);

/* Uniones: body_a = −1 la ata al mundo. Puntos y ejes en el mundo, tal como están los cuerpos al crearla. */
UJ_API int uj_joint_fixed(uj_world* world, int body_a, int body_b, int* joint);
/* Bisagra: eje axis por point; normal ⟂ axis marca el ángulo 0. min < max en radianes limita (min ≥ max: sin límite). */
UJ_API int uj_joint_hinge(uj_world* world, int body_a, int body_b, const float* point, const float* axis, const float* normal,
                          float min, float max, float max_friction_torque, int* joint);
/* Deslizadera a lo largo de axis (normal ⟂ axis fija el giro); min < max en metros limita. */
UJ_API int uj_joint_slider(uj_world* world, int body_a, int body_b, const float* point, const float* axis, const float* normal,
                           float min, float max, float max_friction_force, int* joint);
/* Seis grados: marco en point con ejes axis_x y axis_y; por grado (tx, ty, tz, rx, ry, rz) limit_min y limit_max:
 * min > max lo fija, ±inf lo deja libre y un intervalo finito lo limita. */
UJ_API int uj_joint_six_dof(uj_world* world, int body_a, int body_b, const float* point, const float* axis_x, const float* axis_y,
                            const float* limit_min, const float* limit_max, int* joint);
/* Engranaje: giro_a = −ratio·giro_b; hinge_a y hinge_b son las bisagras de cada rueda (−1 si no hay: deriva sin corregir). */
UJ_API int uj_joint_gear(uj_world* world, int body_a, int body_b, const float* axis_a, const float* axis_b, float ratio,
                         int hinge_a, int hinge_b, int* joint);
/* Piñón (a) y cremallera (b): giro del piñón = ratio·avance de la cremallera (rad/m). */
UJ_API int uj_joint_rack_pinion(uj_world* world, int pinion, int rack, const float* hinge_axis, const float* slider_axis, float ratio,
                                int hinge, int slider, int* joint);
/* Distancia entre point_a y point_b dentro de [min, max] (−1, −1: la de ahora); frequency > 0 la hace resorte. */
UJ_API int uj_joint_distance(uj_world* world, int body_a, int body_b, const float* point_a, const float* point_b, float min, float max,
                             float frequency, float damping, int* joint);
/* Motor de una bisagra (par, N·m) o una deslizadera (fuerza, N): de velocidad (target en rad/s o m/s) o de posición (target
 * en rad o m, con un resorte de frequency Hz y damping). limit es el par o la fuerza máxima. */
UJ_API int uj_joint_motor(uj_world* world, int joint, int state, float target, float limit, float frequency, float damping);
/* Ángulo de una bisagra (rad) o posición de una deslizadera (m). */
UJ_API int uj_joint_value(uj_world* world, int joint, float* value);
/* Lo que hizo la unión en el último subpaso: impulso de posición (N·s, módulo), de giro (N·m·s, módulo) y del motor. */
UJ_API int uj_joint_impulse(uj_world* world, int joint, float* linear, float* angular, float* motor);
UJ_API int uj_joint_enable(uj_world* world, int joint, int enabled);

/* Arrastre con el ratón: un resorte de frequency Hz y damping (1 = crítico) entre point (mundo, sobre el cuerpo) y un ancla que
 * se mueve con uj_drag_move. El ancla no choca con nada. */
UJ_API int uj_drag_begin(uj_world* world, int body, const float* point, float frequency, float damping, int* drag);
UJ_API int uj_drag_move(uj_world* world, int drag, const float* target, float dt);
UJ_API int uj_drag_end(uj_world* world, int drag);

/* Rayo desde origin con dirección y largo direction: el primer cuerpo (−1 si nada), la fracción del largo y la normal. */
UJ_API int uj_raycast(uj_world* world, const float* origin, const float* direction, int* body, float* fraction, float* normal);

#ifdef __cplusplus
}
#endif

#endif
