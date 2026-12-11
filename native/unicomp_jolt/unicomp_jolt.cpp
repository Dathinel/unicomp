// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// unicomp_jolt: API en C del motor de física de Unicomp sobre Jolt Physics 5.7 (ver unicomp_jolt.h).
#include <Jolt/Jolt.h>

#include <Jolt/Core/Factory.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/OffsetCenterOfMassShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/FixedConstraint.h>
#include <Jolt/Physics/Constraints/GearConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/RackAndPinionConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>
#include <Jolt/Physics/PhysicsSettings.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/RegisterTypes.h>

#include <cfloat>
#include <cmath>
#include <cstring>
#include <memory>
#include <mutex>
#include <new>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#define UNICOMP_JOLT_BUILD
#include "unicomp_jolt.h"

using namespace JPH;

namespace
{
thread_local std::string lastError;

int Fail(int status, const char* message)
{
  lastError = message;
  return status;
}

int Fail(int status, const std::string& message)
{
  lastError = message;
  return status;
}

bool Finite(const float* v, int n)
{
  if (v == nullptr) return false;
  for (int i = 0; i < n; i++)
    if (!std::isfinite(v[i])) return false;
  return true;
}

// Dentro, Jolt trabaja en milímetros y gramos: con metros y kilogramos, la inercia de una pieza de pocos milímetros (< 1e-6 kg·m²)
// la da por nula MotionProperties y la cambia por la de una esfera de 1 m; y sus tolerancias de serie (GJK 1e-4) son de piezas
// de un metro. La API sigue en el SI: todo se convierte en la frontera.
constexpr float kL = 1000.0f;            // m -> mm
constexpr float kM = 1000.0f;            // kg -> g
constexpr float kForce = kM * kL;        // N -> g·mm/s²; también N·s
constexpr float kTorque = kM * kL * kL;  // N·m -> g·mm²/s²; también kg·m²

Vec3 V(const float* v, float scale = 1.0f) { return Vec3(v[0], v[1], v[2]) * scale; }
RVec3 R(const float* v) { return RVec3(v[0], v[1], v[2]) * kL; }

void Out3(Vec3Arg v, float* out, float scale = 1.0f)
{
  out[0] = v.GetX() / scale;
  out[1] = v.GetY() / scale;
  out[2] = v.GetZ() / scale;
}

// Cuaternión normalizado; null si no es finito o es casi nulo.
bool Q(const float* q, Quat& out)
{
  if (!Finite(q, 4)) return false;
  Quat r(q[0], q[1], q[2], q[3]);
  float len = r.Length();
  if (len < 1e-6f) return false;
  out = r / len;
  return true;
}

bool UnitAxis(const float* v, Vec3& out)
{
  if (!Finite(v, 3)) return false;
  Vec3 a = V(v);
  float len = a.Length();
  if (len < 1e-9f) return false;
  out = a / len;
  return true;
}

namespace Layers
{
constexpr ObjectLayer Static = 0;
constexpr ObjectLayer Moving = 1;
constexpr ObjectLayer Ghost = 2;
constexpr ObjectLayer Count = 3;
}  // namespace Layers

namespace BroadLayers
{
constexpr BroadPhaseLayer Static(0);
constexpr BroadPhaseLayer Moving(1);
constexpr uint Count = 2;
}  // namespace BroadLayers

class BroadLayerMap final : public BroadPhaseLayerInterface
{
public:
  uint GetNumBroadPhaseLayers() const override { return BroadLayers::Count; }
  BroadPhaseLayer GetBroadPhaseLayer(ObjectLayer layer) const override { return layer == Layers::Static ? BroadLayers::Static : BroadLayers::Moving; }
#if defined(JPH_EXTERNAL_PROFILE) || defined(JPH_PROFILE_ENABLED)
  const char* GetBroadPhaseLayerName(BroadPhaseLayer layer) const override { return layer == BroadLayers::Static ? "Static" : "Moving"; }
#endif
};

class ObjectVsBroad final : public ObjectVsBroadPhaseLayerFilter
{
public:
  bool ShouldCollide(ObjectLayer layer, BroadPhaseLayer broad) const override
  {
    if (layer == Layers::Ghost) return false;
    return layer == Layers::Moving || broad == BroadLayers::Moving;
  }
};

class ObjectPairs final : public ObjectLayerPairFilter
{
public:
  bool ShouldCollide(ObjectLayer a, ObjectLayer b) const override
  {
    if (a == Layers::Ghost || b == Layers::Ghost) return false;
    return a == Layers::Moving || b == Layers::Moving;
  }
};

uint64_t PairKey(uint32_t a, uint32_t b) { return a < b ? (uint64_t(a) << 32 | b) : (uint64_t(b) << 32 | a); }

// Datos de usuario del cuerpo: índice propio abajo y material + 1 arriba (0 = sin material).
uint32_t IndexOf(const Body& b) { return uint32_t(b.GetUserData() & 0xffffffffu); }
int MaterialOf(const Body& b) { return int(b.GetUserData() >> 32) - 1; }

// Pares de materiales y pares de cuerpos que no chocan. Solo se escriben entre pasos; durante el paso, los hilos de Jolt solo leen.
class Contacts final : public ContactListener
{
public:
  std::unordered_map<uint64_t, std::pair<float, float>> materialPairs;
  std::unordered_set<uint64_t> ignored;
  // Velocidad de superficie de cada banda (mm/s, en el marco del cuerpo).
  std::unordered_map<uint32_t, Vec3> surface;

  ValidateResult OnContactValidate(const Body& a, const Body& b, RVec3Arg, const CollideShapeResult&) override
  {
    return !ignored.empty() && ignored.count(PairKey(IndexOf(a), IndexOf(b))) != 0 ? ValidateResult::RejectAllContactsForThisBodyPair
                                                                                     : ValidateResult::AcceptAllContactsForThisBodyPair;
  }

  void OnContactAdded(const Body& a, const Body& b, const ContactManifold&, ContactSettings& io) override { Apply(a, b, io); }
  void OnContactPersisted(const Body& a, const Body& b, const ContactManifold&, ContactSettings& io) override { Apply(a, b, io); }

private:
  void Apply(const Body& a, const Body& b, ContactSettings& io) const
  {
    // Bandas transportadoras (como ConveyorBeltTest de Jolt): la superficie de b menos la de a, cada una girada con su cuerpo.
    if (!surface.empty())
    {
      auto sa = surface.find(IndexOf(a)), sb = surface.find(IndexOf(b));
      if (sa != surface.end()) io.mRelativeLinearSurfaceVelocity -= a.GetRotation() * sa->second;
      if (sb != surface.end()) io.mRelativeLinearSurfaceVelocity += b.GetRotation() * sb->second;
    }
    int ma = MaterialOf(a), mb = MaterialOf(b);
    if (ma < 0 || mb < 0 || materialPairs.empty()) return;
    auto it = materialPairs.find(PairKey(uint32_t(ma), uint32_t(mb)));
    if (it == materialPairs.end()) return;
    io.mCombinedFriction = it->second.first;
    io.mCombinedRestitution = it->second.second;
  }
};

std::once_flag joltReady;

void InitJolt()
{
  RegisterDefaultAllocator();
  Factory::sInstance = new Factory();
  RegisterTypes();
}

struct Drag
{
  Body* anchor = nullptr;
  Ref<TwoBodyConstraint> constraint;
  BodyID body;
};
}  // namespace

struct uj_world
{
  BroadLayerMap broadLayers;
  ObjectVsBroad objectVsBroad;
  ObjectPairs objectPairs;
  std::unique_ptr<TempAllocatorImpl> temp;
  std::unique_ptr<JobSystem> jobs;
  PhysicsSystem system;
  Contacts contacts;
  std::vector<RefConst<Shape>> shapes;
  std::vector<BodyID> bodies;
  std::vector<Ref<TwoBodyConstraint>> joints;
  std::vector<Drag> drags;

  BodyInterface& Bodies() { return system.GetBodyInterfaceNoLock(); }

  ~uj_world()
  {
    for (auto& d : drags)
      if (d.constraint != nullptr) system.RemoveConstraint(d.constraint);
    for (auto& j : joints) system.RemoveConstraint(j);
    for (auto& d : drags)
      if (d.anchor != nullptr) Bodies().DestroyBody(d.anchor->GetID());
    if (!bodies.empty())
    {
      Bodies().RemoveBodies(bodies.data(), int(bodies.size()));
      Bodies().DestroyBodies(bodies.data(), int(bodies.size()));
    }
  }
};

namespace
{
bool BodyOk(uj_world* w, int b) { return w != nullptr && b >= 0 && b < int(w->bodies.size()); }
bool ShapeOk(uj_world* w, int s) { return w != nullptr && s >= 0 && s < int(w->shapes.size()); }
bool JointOk(uj_world* w, int j) { return w != nullptr && j >= 0 && j < int(w->joints.size()); }
// −1 es el mundo.
bool EndOk(uj_world* w, int b) { return b == -1 || BodyOk(w, b); }
BodyID IdOf(uj_world* w, int b) { return b == -1 ? BodyID() : w->bodies[size_t(b)]; }

int AddShape(uj_world* w, const ShapeSettings::ShapeResult& result, int* shape)
{
  if (result.HasError()) return Fail(UJ_OPERATION_FAILED, std::string("Jolt no pudo crear la forma: ") + result.GetError().c_str());
  w->shapes.push_back(result.Get());
  *shape = int(w->shapes.size()) - 1;
  return UJ_OK;
}

int AddJoint(uj_world* w, int a, int b, const TwoBodyConstraintSettings& settings, int* joint)
{
  if (a == b) return Fail(UJ_INVALID_ARGUMENT, "Una unión necesita dos cuerpos distintos.");
  TwoBodyConstraint* c = w->Bodies().CreateConstraint(&settings, IdOf(w, a), IdOf(w, b));
  if (c == nullptr) return Fail(UJ_OPERATION_FAILED, "Jolt no pudo crear la unión.");
  w->system.AddConstraint(c);
  w->joints.emplace_back(c);
  *joint = int(w->joints.size()) - 1;
  // Los dos cuerpos de una unión se tocan en el eje: no chocan entre sí.
  if (a >= 0 && b >= 0) w->contacts.ignored.insert(PairKey(uint32_t(a), uint32_t(b)));
  if (a >= 0) w->Bodies().ActivateBody(IdOf(w, a));
  if (b >= 0) w->Bodies().ActivateBody(IdOf(w, b));
  return UJ_OK;
}
}  // namespace

extern "C" {

UJ_API int uj_api_version(void) { return UJ_API_VERSION; }

UJ_API int uj_jolt_version(char* buffer, int capacity)
{
  char text[32];
  std::snprintf(text, sizeof text, "%d.%d.%d", JPH_VERSION_MAJOR, JPH_VERSION_MINOR, JPH_VERSION_PATCH);
  int n = int(std::strlen(text));
  if (buffer == nullptr || capacity <= n) return Fail(UJ_BUFFER_TOO_SMALL, "Búfer corto para la versión.");
  std::memcpy(buffer, text, size_t(n) + 1);
  return UJ_OK;
}

UJ_API int uj_last_error(char* buffer, int capacity, int* length)
{
  if (length != nullptr) *length = int(lastError.size());
  if (buffer == nullptr || capacity <= int(lastError.size())) return UJ_BUFFER_TOO_SMALL;
  std::memcpy(buffer, lastError.c_str(), lastError.size() + 1);
  return UJ_OK;
}

UJ_API int uj_world_create(int max_bodies, int threads, uj_world** world)
{
  if (world == nullptr || max_bodies < 1 || max_bodies > 65536 || threads < 0 || threads > 64)
    return Fail(UJ_INVALID_ARGUMENT, "Mundo: hace falta 1–65536 cuerpos y 0–64 hilos.");
  std::call_once(joltReady, InitJolt);
  auto* w = new (std::nothrow) uj_world();
  if (w == nullptr) return Fail(UJ_UNKNOWN, "Sin memoria para el mundo.");
  w->temp = std::make_unique<TempAllocatorImpl>(16u * 1024u * 1024u);
  if (threads == 0)
    w->jobs = std::make_unique<JobSystemSingleThreaded>(cMaxPhysicsJobs);
  else
    w->jobs = std::make_unique<JobSystemThreadPool>(cMaxPhysicsJobs, cMaxPhysicsBarriers, threads);
  uint n = uint(max_bodies) + 64;  // y las anclas de arrastre
  w->system.Init(n, 0, n * 4, n * 8, w->broadLayers, w->objectVsBroad, w->objectPairs);
  // Escalas de un montaje (piezas de milímetros) en vez de las de serie, pensadas para objetos de un metro.
  // En milímetros: contacto especulativo de 1 mm, holgura de 0,1 mm, reposo por debajo de 2 mm/s, restitución desde 50 mm/s.
  PhysicsSettings s;
  s.mSpeculativeContactDistance = 1.0f;
  s.mPenetrationSlop = 0.1f;
  s.mMaxPenetrationDistance = 10.0f;
  s.mManifoldTolerance = 0.1f;
  s.mContactPointPreserveLambdaMaxDistSq = Square(0.3f);
  s.mBodyPairCacheMaxDeltaPositionSq = Square(0.1f);
  s.mMinVelocityForRestitution = 50.0f;
  s.mPointVelocitySleepThreshold = 2.0f;
  w->system.SetPhysicsSettings(s);
  w->system.SetGravity(Vec3(0, -9.81f * kL, 0));
  w->system.SetContactListener(&w->contacts);
  *world = w;
  return UJ_OK;
}

UJ_API void uj_world_free(uj_world* world) { delete world; }

UJ_API int uj_world_set_gravity(uj_world* world, float x, float y, float z)
{
  float g[3] = {x, y, z};
  if (world == nullptr || !Finite(g, 3)) return Fail(UJ_INVALID_ARGUMENT, "Gravedad no válida.");
  world->system.SetGravity(V(g, kL));
  return UJ_OK;
}

UJ_API int uj_world_set_pair(uj_world* world, int material_a, int material_b, float friction, float restitution)
{
  if (world == nullptr || material_a < 0 || material_b < 0 || !std::isfinite(friction) || friction < 0 || !std::isfinite(restitution) ||
      restitution < 0 || restitution > 1)
    return Fail(UJ_INVALID_ARGUMENT, "Par de materiales no válido.");
  world->contacts.materialPairs[PairKey(uint32_t(material_a), uint32_t(material_b))] = {friction, restitution};
  return UJ_OK;
}

UJ_API int uj_world_step(uj_world* world, float dt, int collision_steps)
{
  if (world == nullptr || !std::isfinite(dt) || dt <= 0 || dt > 1 || collision_steps < 1 || collision_steps > 16)
    return Fail(UJ_INVALID_ARGUMENT, "Paso no válido.");
  EPhysicsUpdateError e = world->system.Update(dt, collision_steps, world->temp.get(), world->jobs.get());
  if (e != EPhysicsUpdateError::None) return Fail(UJ_OPERATION_FAILED, "Jolt se quedó sin sitio en el paso (demasiados contactos o pares).");
  return UJ_OK;
}

UJ_API int uj_world_body_count(uj_world* world, int* count)
{
  if (world == nullptr || count == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Mundo nulo.");
  *count = int(world->bodies.size());
  return UJ_OK;
}

UJ_API int uj_world_read_poses(uj_world* world, float* poses, int count)
{
  if (world == nullptr || poses == nullptr || count < 0 || count > int(world->bodies.size())) return Fail(UJ_INVALID_ARGUMENT, "Lectura de poses no válida.");
  auto& bi = world->Bodies();
  for (int i = 0; i < count; i++)
  {
    RVec3 p;
    Quat q;
    bi.GetPositionAndRotation(world->bodies[size_t(i)], p, q);
    float* o = poses + size_t(i) * 7;
    o[0] = float(p.GetX()) / kL;
    o[1] = float(p.GetY()) / kL;
    o[2] = float(p.GetZ()) / kL;
    o[3] = q.GetX();
    o[4] = q.GetY();
    o[5] = q.GetZ();
    o[6] = q.GetW();
  }
  return UJ_OK;
}

UJ_API int uj_shape_box(uj_world* world, float hx, float hy, float hz, float convex_radius, int* shape)
{
  float h[3] = {hx, hy, hz};
  if (world == nullptr || shape == nullptr || !Finite(h, 3) || hx <= 0 || hy <= 0 || hz <= 0 || !std::isfinite(convex_radius) || convex_radius < 0 ||
      convex_radius > std::fmin(hx, std::fmin(hy, hz)))
    return Fail(UJ_INVALID_ARGUMENT, "Caja no válida (medias medidas positivas y radio que quepa).");
  return AddShape(world, BoxShapeSettings(Vec3(hx, hy, hz) * kL, convex_radius * kL).Create(), shape);
}

UJ_API int uj_shape_sphere(uj_world* world, float radius, int* shape)
{
  if (world == nullptr || shape == nullptr || !std::isfinite(radius) || radius <= 0) return Fail(UJ_INVALID_ARGUMENT, "Esfera no válida.");
  return AddShape(world, SphereShapeSettings(radius * kL).Create(), shape);
}

UJ_API int uj_shape_cylinder(uj_world* world, float half_height, float radius, float convex_radius, int* shape)
{
  if (world == nullptr || shape == nullptr || !std::isfinite(half_height) || !std::isfinite(radius) || half_height <= 0 || radius <= 0 ||
      !std::isfinite(convex_radius) || convex_radius < 0 || convex_radius > std::fmin(half_height, radius))
    return Fail(UJ_INVALID_ARGUMENT, "Cilindro no válido.");
  return AddShape(world, CylinderShapeSettings(half_height * kL, radius * kL, convex_radius * kL).Create(), shape);
}

UJ_API int uj_shape_convex(uj_world* world, const float* xyz, int count, float convex_radius, int* shape)
{
  if (world == nullptr || shape == nullptr || count < 4 || !Finite(xyz, 3 * count) || !std::isfinite(convex_radius) || convex_radius < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Casco convexo no válido (hacen falta 4 puntos o más).");
  Array<Vec3> points;
  points.reserve(size_t(count));
  for (int i = 0; i < count; i++) points.push_back(V(xyz + 3 * i, kL));
  ConvexHullShapeSettings settings(points, convex_radius * kL);
  // En milímetros: 0,01 mm, para que no se coma las piezas pequeñas.
  settings.mHullTolerance = 0.01f;
  return AddShape(world, settings.Create(), shape);
}

UJ_API int uj_shape_mesh(uj_world* world, const float* xyz, int vertex_count, const int* tri, int triangle_count, int* shape)
{
  if (world == nullptr || shape == nullptr || vertex_count < 3 || triangle_count < 1 || tri == nullptr || !Finite(xyz, 3 * vertex_count))
    return Fail(UJ_INVALID_ARGUMENT, "Malla no válida.");
  VertexList vertices;
  vertices.reserve(size_t(vertex_count));
  for (int i = 0; i < vertex_count; i++) vertices.push_back(Float3(xyz[3 * i] * kL, xyz[3 * i + 1] * kL, xyz[3 * i + 2] * kL));
  IndexedTriangleList triangles;
  triangles.reserve(size_t(triangle_count));
  for (int i = 0; i < triangle_count; i++)
  {
    int a = tri[3 * i], b = tri[3 * i + 1], c = tri[3 * i + 2];
    if (a < 0 || b < 0 || c < 0 || a >= vertex_count || b >= vertex_count || c >= vertex_count) return Fail(UJ_INVALID_ARGUMENT, "Índice de triángulo fuera de la malla.");
    triangles.push_back(IndexedTriangle(uint32(a), uint32(b), uint32(c)));
  }
  return AddShape(world, MeshShapeSettings(std::move(vertices), std::move(triangles)).Create(), shape);
}

UJ_API int uj_shape_compound(uj_world* world, const int* shapes, const float* positions, const float* rotations, int count, int* shape)
{
  if (world == nullptr || shape == nullptr || shapes == nullptr || count < 1 || !Finite(positions, 3 * count) || !Finite(rotations, 4 * count))
    return Fail(UJ_INVALID_ARGUMENT, "Compuesto no válido.");
  StaticCompoundShapeSettings settings;
  for (int i = 0; i < count; i++)
  {
    Quat q;
    if (!ShapeOk(world, shapes[i]) || !Q(rotations + 4 * i, q)) return Fail(UJ_INVALID_ARGUMENT, "Compuesto: forma o giro no válido.");
    settings.AddShape(V(positions + 3 * i, kL), q, world->shapes[size_t(shapes[i])]);
  }
  return AddShape(world, settings.Create(), shape);
}

UJ_API int uj_shape_info(uj_world* world, int shape, float* volume, float* com)
{
  if (!ShapeOk(world, shape) || volume == nullptr || com == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Forma no válida.");
  const Shape* s = world->shapes[size_t(shape)];
  *volume = s->GetVolume() / (kL * kL * kL);
  Out3(s->GetCenterOfMass(), com, kL);
  return UJ_OK;
}

UJ_API int uj_body_add(uj_world* world, const uj_body_desc* d, int* body)
{
  if (world == nullptr || d == nullptr || body == nullptr || !ShapeOk(world, d->shape) || d->motion < UJ_STATIC || d->motion > UJ_DYNAMIC ||
      !Finite(d->position, 3) || !std::isfinite(d->mass) || d->mass < 0 || !Finite(d->com, 3) || !Finite(d->inertia, 6) ||
      !std::isfinite(d->friction) || d->friction < 0 || !std::isfinite(d->restitution) || d->restitution < 0 || d->restitution > 1 ||
      !std::isfinite(d->linear_damping) || d->linear_damping < 0 || !std::isfinite(d->angular_damping) || d->angular_damping < 0 || d->material < -1)
    return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  Quat q;
  if (!Q(d->rotation, q)) return Fail(UJ_INVALID_ARGUMENT, "Giro del cuerpo no válido.");
  RefConst<Shape> shape = world->shapes[size_t(d->shape)];
  if (d->motion == UJ_DYNAMIC && shape->GetSubType() == EShapeSubType::Mesh)
    return Fail(UJ_INVALID_ARGUMENT, "Una malla de triángulos solo vale para un cuerpo fijo o cinemático.");
  if (d->has_com)
  {
    auto r = OffsetCenterOfMassShapeSettings(V(d->com, kL) - shape->GetCenterOfMass(), shape).Create();
    if (r.HasError()) return Fail(UJ_OPERATION_FAILED, std::string("Centro de masa: ") + r.GetError().c_str());
    shape = r.Get();
  }
  auto motion = d->motion == UJ_STATIC ? EMotionType::Static : d->motion == UJ_KINEMATIC ? EMotionType::Kinematic : EMotionType::Dynamic;
  BodyCreationSettings s(shape, R(d->position), q, motion, motion == EMotionType::Static ? Layers::Static : Layers::Moving);
  s.mFriction = d->friction;
  s.mRestitution = d->restitution;
  s.mLinearDamping = d->linear_damping;
  s.mAngularDamping = d->angular_damping;
  s.mMotionQuality = d->ccd ? EMotionQuality::LinearCast : EMotionQuality::Discrete;
  // Los servos y las ruedas giran a más de las 15 vueltas por segundo de serie.
  s.mMaxAngularVelocity = 500.0f;
  s.mMaxLinearVelocity = 500.0f * kL;
  s.mUserData = (uint64_t(uint32_t(d->material + 1)) << 32) | uint32_t(world->bodies.size());
  if (motion != EMotionType::Static)
  {
    // Sin masa: la de la forma a 1000 kg/m³ (1e-3 g/mm³).
    float grams = d->mass > 0 ? d->mass * kM : shape->GetVolume() * 1.0e-3f;
    if (!(grams > 0)) return Fail(UJ_INVALID_ARGUMENT, "El cuerpo no tiene masa ni volumen.");
    if (d->has_inertia && d->mass > 0)
    {
      float I[6];
      for (int i = 0; i < 6; i++) I[i] = d->inertia[i] * kTorque;
      s.mOverrideMassProperties = EOverrideMassProperties::MassAndInertiaProvided;
      s.mMassPropertiesOverride.mMass = grams;
      s.mMassPropertiesOverride.mInertia = Mat44(Vec4(I[0], I[3], I[4], 0), Vec4(I[3], I[1], I[5], 0), Vec4(I[4], I[5], I[2], 0), Vec4(0, 0, 0, 1));
    }
    else
    {
      s.mOverrideMassProperties = EOverrideMassProperties::CalculateInertia;
      s.mMassPropertiesOverride.mMass = grams;
    }
  }
  Body* b = world->Bodies().CreateBody(s);
  if (b == nullptr) return Fail(UJ_OPERATION_FAILED, "No caben más cuerpos en el mundo.");
  world->Bodies().AddBody(b->GetID(), motion == EMotionType::Static ? EActivation::DontActivate : EActivation::Activate);
  world->bodies.push_back(b->GetID());
  *body = int(world->bodies.size()) - 1;
  return UJ_OK;
}

UJ_API int uj_body_pose(uj_world* world, int body, float* position, float* rotation)
{
  if (!BodyOk(world, body) || position == nullptr || rotation == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  RVec3 p;
  Quat q;
  world->Bodies().GetPositionAndRotation(IdOf(world, body), p, q);
  position[0] = float(p.GetX()) / kL;
  position[1] = float(p.GetY()) / kL;
  position[2] = float(p.GetZ()) / kL;
  rotation[0] = q.GetX();
  rotation[1] = q.GetY();
  rotation[2] = q.GetZ();
  rotation[3] = q.GetW();
  return UJ_OK;
}

UJ_API int uj_body_set_pose(uj_world* world, int body, const float* position, const float* rotation)
{
  Quat q;
  if (!BodyOk(world, body) || !Finite(position, 3) || !Q(rotation, q)) return Fail(UJ_INVALID_ARGUMENT, "Pose no válida.");
  world->Bodies().SetPositionAndRotation(IdOf(world, body), R(position), q, EActivation::Activate);
  return UJ_OK;
}

UJ_API int uj_body_velocity(uj_world* world, int body, float* linear, float* angular)
{
  if (!BodyOk(world, body) || linear == nullptr || angular == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  Vec3 l, a;
  world->Bodies().GetLinearAndAngularVelocity(IdOf(world, body), l, a);
  Out3(l, linear, kL);
  Out3(a, angular);
  return UJ_OK;
}

UJ_API int uj_body_set_velocity(uj_world* world, int body, const float* linear, const float* angular)
{
  if (!BodyOk(world, body) || !Finite(linear, 3) || !Finite(angular, 3)) return Fail(UJ_INVALID_ARGUMENT, "Velocidad no válida.");
  world->Bodies().SetLinearAndAngularVelocity(IdOf(world, body), V(linear, kL), V(angular));
  world->Bodies().ActivateBody(IdOf(world, body));
  return UJ_OK;
}

UJ_API int uj_body_mass(uj_world* world, int body, float* com, float* mass, int* sleeping)
{
  if (!BodyOk(world, body) || com == nullptr || mass == nullptr || sleeping == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  BodyLockRead lock(world->system.GetBodyLockInterfaceNoLock(), IdOf(world, body));
  const Body& b = lock.GetBody();
  RVec3 c = b.GetCenterOfMassPosition();
  com[0] = float(c.GetX()) / kL;
  com[1] = float(c.GetY()) / kL;
  com[2] = float(c.GetZ()) / kL;
  const MotionProperties* m = b.GetMotionPropertiesUnchecked();
  *mass = b.IsStatic() || m == nullptr || m->GetInverseMassUnchecked() == 0 ? 0.0f : 1.0f / m->GetInverseMassUnchecked() / kM;
  *sleeping = b.IsActive() ? 0 : 1;
  return UJ_OK;
}

UJ_API int uj_body_add_force(uj_world* world, int body, const float* force, const float* point)
{
  if (!BodyOk(world, body) || !Finite(force, 3) || (point != nullptr && !Finite(point, 3))) return Fail(UJ_INVALID_ARGUMENT, "Fuerza no válida.");
  if (point == nullptr)
    world->Bodies().AddForce(IdOf(world, body), V(force, kForce));
  else
    world->Bodies().AddForce(IdOf(world, body), V(force, kForce), R(point));
  return UJ_OK;
}

UJ_API int uj_body_add_torque(uj_world* world, int body, const float* torque)
{
  if (!BodyOk(world, body) || !Finite(torque, 3)) return Fail(UJ_INVALID_ARGUMENT, "Par no válido.");
  world->Bodies().AddTorque(IdOf(world, body), V(torque, kTorque));
  return UJ_OK;
}

UJ_API int uj_body_add_impulse(uj_world* world, int body, const float* impulse, const float* point)
{
  if (!BodyOk(world, body) || !Finite(impulse, 3) || (point != nullptr && !Finite(point, 3))) return Fail(UJ_INVALID_ARGUMENT, "Impulso no válido.");
  if (point == nullptr)
    world->Bodies().AddImpulse(IdOf(world, body), V(impulse, kForce));
  else
    world->Bodies().AddImpulse(IdOf(world, body), V(impulse, kForce), R(point));
  return UJ_OK;
}

UJ_API int uj_body_move_kinematic(uj_world* world, int body, const float* position, const float* rotation, float dt)
{
  Quat q;
  if (!BodyOk(world, body) || !Finite(position, 3) || !Q(rotation, q) || !std::isfinite(dt) || dt <= 0) return Fail(UJ_INVALID_ARGUMENT, "Movimiento no válido.");
  if (world->Bodies().GetMotionType(IdOf(world, body)) != EMotionType::Kinematic) return Fail(UJ_INVALID_ARGUMENT, "El cuerpo no es cinemático.");
  world->Bodies().MoveKinematic(IdOf(world, body), R(position), q, dt);
  return UJ_OK;
}

UJ_API int uj_body_set_ccd(uj_world* world, int body, int ccd)
{
  if (!BodyOk(world, body)) return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  world->Bodies().SetMotionQuality(IdOf(world, body), ccd ? EMotionQuality::LinearCast : EMotionQuality::Discrete);
  return UJ_OK;
}

UJ_API int uj_body_set_surface_velocity(uj_world* world, int body, const float* velocity)
{
  if (!BodyOk(world, body) || velocity == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Cuerpo no válido.");
  Vec3 v = V(velocity, kL);
  if (v.IsNearZero(0.0f)) world->contacts.surface.erase(uint32_t(body));
  else world->contacts.surface[uint32_t(body)] = v;
  return UJ_OK;
}

UJ_API int uj_world_ignore_pair(uj_world* world, int body_a, int body_b)
{
  if (!BodyOk(world, body_a) || !BodyOk(world, body_b) || body_a == body_b) return Fail(UJ_INVALID_ARGUMENT, "Par de cuerpos no válido.");
  world->contacts.ignored.insert(PairKey(uint32_t(body_a), uint32_t(body_b)));
  return UJ_OK;
}

UJ_API int uj_joint_fixed(uj_world* world, int body_a, int body_b, int* joint)
{
  if (!EndOk(world, body_a) || !EndOk(world, body_b) || joint == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Unión fija no válida.");
  FixedConstraintSettings s;
  s.mAutoDetectPoint = true;
  return AddJoint(world, body_a, body_b, s, joint);
}

UJ_API int uj_joint_hinge(uj_world* world, int body_a, int body_b, const float* point, const float* axis, const float* normal, float min, float max,
                          float max_friction_torque, int* joint)
{
  Vec3 a, n;
  if (!EndOk(world, body_a) || !EndOk(world, body_b) || joint == nullptr || !Finite(point, 3) || !UnitAxis(axis, a) || !UnitAxis(normal, n) ||
      std::fabs(a.Dot(n)) > 1e-3f || std::isnan(min) || std::isnan(max) || !std::isfinite(max_friction_torque) || max_friction_torque < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Bisagra no válida (eje y normal unitarios y perpendiculares).");
  HingeConstraintSettings s;
  s.mPoint1 = s.mPoint2 = R(point);
  s.mHingeAxis1 = s.mHingeAxis2 = a;
  s.mNormalAxis1 = s.mNormalAxis2 = n;
  if (min < max)
  {
    s.mLimitsMin = std::fmax(min, -JPH_PI);
    s.mLimitsMax = std::fmin(max, JPH_PI);
  }
  s.mMaxFrictionTorque = max_friction_torque * kTorque;
  return AddJoint(world, body_a, body_b, s, joint);
}

UJ_API int uj_joint_slider(uj_world* world, int body_a, int body_b, const float* point, const float* axis, const float* normal, float min, float max,
                           float max_friction_force, int* joint)
{
  Vec3 a, n;
  if (!EndOk(world, body_a) || !EndOk(world, body_b) || joint == nullptr || !Finite(point, 3) || !UnitAxis(axis, a) || !UnitAxis(normal, n) ||
      std::fabs(a.Dot(n)) > 1e-3f || std::isnan(min) || std::isnan(max) || !std::isfinite(max_friction_force) || max_friction_force < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Deslizadera no válida (eje y normal unitarios y perpendiculares).");
  SliderConstraintSettings s;
  s.mPoint1 = s.mPoint2 = R(point);
  s.mSliderAxis1 = s.mSliderAxis2 = a;
  s.mNormalAxis1 = s.mNormalAxis2 = n;
  if (min < max)
  {
    s.mLimitsMin = std::isfinite(min) ? min * kL : -FLT_MAX;
    s.mLimitsMax = std::isfinite(max) ? max * kL : FLT_MAX;
  }
  s.mMaxFrictionForce = max_friction_force * kForce;
  return AddJoint(world, body_a, body_b, s, joint);
}

UJ_API int uj_joint_six_dof(uj_world* world, int body_a, int body_b, const float* point, const float* axis_x, const float* axis_y,
                            const float* limit_min, const float* limit_max, int* joint)
{
  Vec3 x, y;
  if (!EndOk(world, body_a) || !EndOk(world, body_b) || joint == nullptr || !Finite(point, 3) || !UnitAxis(axis_x, x) || !UnitAxis(axis_y, y) ||
      std::fabs(x.Dot(y)) > 1e-3f || limit_min == nullptr || limit_max == nullptr)
    return Fail(UJ_INVALID_ARGUMENT, "Unión de seis grados no válida.");
  SixDOFConstraintSettings s;
  s.mPosition1 = s.mPosition2 = R(point);
  s.mAxisX1 = s.mAxisX2 = x;
  s.mAxisY1 = s.mAxisY2 = y;
  for (int i = 0; i < SixDOFConstraintSettings::EAxis::Num; i++)
  {
    auto axis = SixDOFConstraintSettings::EAxis(i);
    float lo = limit_min[i], hi = limit_max[i];
    if (std::isnan(lo) || std::isnan(hi)) return Fail(UJ_INVALID_ARGUMENT, "Límite no válido en la unión de seis grados.");
    if (lo > hi)
      s.MakeFixedAxis(axis);
    else if (std::isinf(lo) && std::isinf(hi))
      s.MakeFreeAxis(axis);
    else
    {
      float k = i < 3 ? kL : 1.0f;  // las tres primeras son traslaciones
      s.SetLimitedAxis(axis, std::isfinite(lo) ? lo * k : -FLT_MAX, std::isfinite(hi) ? hi * k : FLT_MAX);
    }
  }
  return AddJoint(world, body_a, body_b, s, joint);
}

UJ_API int uj_joint_gear(uj_world* world, int body_a, int body_b, const float* axis_a, const float* axis_b, float ratio, int hinge_a, int hinge_b,
                         int* joint)
{
  Vec3 a, b;
  if (!BodyOk(world, body_a) || !BodyOk(world, body_b) || joint == nullptr || !UnitAxis(axis_a, a) || !UnitAxis(axis_b, b) || !std::isfinite(ratio) ||
      ratio == 0 || (hinge_a != -1 && !JointOk(world, hinge_a)) || (hinge_b != -1 && !JointOk(world, hinge_b)))
    return Fail(UJ_INVALID_ARGUMENT, "Engranaje no válido.");
  GearConstraintSettings s;
  s.mHingeAxis1 = a;
  s.mHingeAxis2 = b;
  s.mRatio = ratio;
  int status = AddJoint(world, body_a, body_b, s, joint);
  if (status == UJ_OK && hinge_a != -1 && hinge_b != -1)
    static_cast<GearConstraint*>(world->joints[size_t(*joint)].GetPtr())->SetConstraints(world->joints[size_t(hinge_a)], world->joints[size_t(hinge_b)]);
  return status;
}

UJ_API int uj_joint_rack_pinion(uj_world* world, int pinion, int rack, const float* hinge_axis, const float* slider_axis, float ratio, int hinge, int slider,
                                int* joint)
{
  Vec3 h, s2;
  if (!BodyOk(world, pinion) || !BodyOk(world, rack) || joint == nullptr || !UnitAxis(hinge_axis, h) || !UnitAxis(slider_axis, s2) || !std::isfinite(ratio) ||
      ratio == 0 || (hinge != -1 && !JointOk(world, hinge)) || (slider != -1 && !JointOk(world, slider)))
    return Fail(UJ_INVALID_ARGUMENT, "Piñón y cremallera no válidos.");
  RackAndPinionConstraintSettings s;
  s.mHingeAxis = h;
  s.mSliderAxis = s2;
  s.mRatio = ratio / kL;
  int status = AddJoint(world, pinion, rack, s, joint);
  if (status == UJ_OK && hinge != -1 && slider != -1)
    static_cast<RackAndPinionConstraint*>(world->joints[size_t(*joint)].GetPtr())->SetConstraints(world->joints[size_t(hinge)], world->joints[size_t(slider)]);
  return status;
}

UJ_API int uj_joint_distance(uj_world* world, int body_a, int body_b, const float* point_a, const float* point_b, float min, float max, float frequency,
                             float damping, int* joint)
{
  if (!EndOk(world, body_a) || !EndOk(world, body_b) || joint == nullptr || !Finite(point_a, 3) || !Finite(point_b, 3) || std::isnan(min) || std::isnan(max) ||
      !std::isfinite(frequency) || frequency < 0 || !std::isfinite(damping) || damping < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Unión de distancia no válida.");
  DistanceConstraintSettings s;
  s.mPoint1 = R(point_a);
  s.mPoint2 = R(point_b);
  s.mMinDistance = min < 0 ? min : min * kL;
  s.mMaxDistance = max < 0 ? max : max * kL;
  s.mLimitsSpringSettings.mFrequency = frequency;
  s.mLimitsSpringSettings.mDamping = damping;
  return AddJoint(world, body_a, body_b, s, joint);
}

UJ_API int uj_joint_motor(uj_world* world, int joint, int state, float target, float limit, float frequency, float damping)
{
  if (!JointOk(world, joint) || state < UJ_MOTOR_OFF || state > UJ_MOTOR_POSITION || !std::isfinite(target) || std::isnan(limit) || limit < 0 ||
      !std::isfinite(frequency) || frequency < 0 || !std::isfinite(damping) || damping < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Motor no válido.");
  TwoBodyConstraint* c = world->joints[size_t(joint)];
  EMotorState ms = state == UJ_MOTOR_OFF ? EMotorState::Off : state == UJ_MOTOR_VELOCITY ? EMotorState::Velocity : EMotorState::Position;
  if (c->GetSubType() == EConstraintSubType::Hinge)
  {
    auto* h = static_cast<HingeConstraint*>(c);
    h->GetMotorSettings().SetTorqueLimit(std::isfinite(limit) ? limit * kTorque : FLT_MAX);
    h->GetMotorSettings().mSpringSettings = SpringSettings(ESpringMode::FrequencyAndDamping, frequency, damping);
    if (state == UJ_MOTOR_VELOCITY) h->SetTargetAngularVelocity(target);
    if (state == UJ_MOTOR_POSITION) h->SetTargetAngle(target);
    h->SetMotorState(ms);
  }
  else if (c->GetSubType() == EConstraintSubType::Slider)
  {
    auto* s = static_cast<SliderConstraint*>(c);
    s->GetMotorSettings().SetForceLimit(std::isfinite(limit) ? limit * kForce : FLT_MAX);
    s->GetMotorSettings().mSpringSettings = SpringSettings(ESpringMode::FrequencyAndDamping, frequency, damping);
    if (state == UJ_MOTOR_VELOCITY) s->SetTargetVelocity(target * kL);
    if (state == UJ_MOTOR_POSITION) s->SetTargetPosition(target * kL);
    s->SetMotorState(ms);
  }
  else
    return Fail(UJ_INVALID_ARGUMENT, "Solo una bisagra o una deslizadera llevan motor.");
  world->Bodies().ActivateConstraint(c);
  return UJ_OK;
}

UJ_API int uj_joint_value(uj_world* world, int joint, float* value)
{
  if (!JointOk(world, joint) || value == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Unión no válida.");
  TwoBodyConstraint* c = world->joints[size_t(joint)];
  if (c->GetSubType() == EConstraintSubType::Hinge)
    *value = static_cast<HingeConstraint*>(c)->GetCurrentAngle();
  else if (c->GetSubType() == EConstraintSubType::Slider)
    *value = static_cast<SliderConstraint*>(c)->GetCurrentPosition() / kL;
  else
    return Fail(UJ_INVALID_ARGUMENT, "Solo una bisagra o una deslizadera tienen valor.");
  return UJ_OK;
}

UJ_API int uj_joint_impulse(uj_world* world, int joint, float* linear, float* angular, float* motor)
{
  if (!JointOk(world, joint) || linear == nullptr || angular == nullptr || motor == nullptr) return Fail(UJ_INVALID_ARGUMENT, "Unión no válida.");
  TwoBodyConstraint* c = world->joints[size_t(joint)];
  float l = 0, a = 0, m = 0;
  switch (c->GetSubType())
  {
  case EConstraintSubType::Fixed:
  {
    auto* f = static_cast<FixedConstraint*>(c);
    l = f->GetTotalLambdaPosition().Length();
    a = f->GetTotalLambdaRotation().Length();
    break;
  }
  case EConstraintSubType::Hinge:
  {
    auto* h = static_cast<HingeConstraint*>(c);
    auto r = h->GetTotalLambdaRotation();
    l = h->GetTotalLambdaPosition().Length();
    a = std::sqrt(r[0] * r[0] + r[1] * r[1]) + std::fabs(h->GetTotalLambdaRotationLimits());
    m = h->GetTotalLambdaMotor() / kTorque;
    break;
  }
  case EConstraintSubType::Slider:
  {
    auto* s = static_cast<SliderConstraint*>(c);
    auto p = s->GetTotalLambdaPosition();
    l = std::sqrt(p[0] * p[0] + p[1] * p[1]) + std::fabs(s->GetTotalLambdaPositionLimits());
    a = s->GetTotalLambdaRotation().Length();
    m = s->GetTotalLambdaMotor() / kForce;
    break;
  }
  case EConstraintSubType::SixDOF:
  {
    auto* s = static_cast<SixDOFConstraint*>(c);
    l = s->GetTotalLambdaPosition().Length();
    a = s->GetTotalLambdaRotation().Length();
    break;
  }
  case EConstraintSubType::Distance:
    l = std::fabs(static_cast<DistanceConstraint*>(c)->GetTotalLambdaPosition());
    break;
  case EConstraintSubType::Gear:
    a = std::fabs(static_cast<GearConstraint*>(c)->GetTotalLambda());
    break;
  case EConstraintSubType::RackAndPinion:
    a = std::fabs(static_cast<RackAndPinionConstraint*>(c)->GetTotalLambda());
    break;
  default:
    break;
  }
  *linear = l / kForce;
  *angular = a / kTorque;
  *motor = m;
  return UJ_OK;
}

UJ_API int uj_joint_enable(uj_world* world, int joint, int enabled)
{
  if (!JointOk(world, joint)) return Fail(UJ_INVALID_ARGUMENT, "Unión no válida.");
  world->joints[size_t(joint)]->SetEnabled(enabled != 0);
  world->Bodies().ActivateConstraint(world->joints[size_t(joint)]);
  return UJ_OK;
}

UJ_API int uj_drag_begin(uj_world* world, int body, const float* point, float frequency, float damping, int* drag)
{
  if (!BodyOk(world, body) || !Finite(point, 3) || drag == nullptr || !std::isfinite(frequency) || frequency <= 0 || !std::isfinite(damping) || damping < 0)
    return Fail(UJ_INVALID_ARGUMENT, "Arrastre no válido.");
  BodyID id = IdOf(world, body);
  if (world->Bodies().GetMotionType(id) != EMotionType::Dynamic) return Fail(UJ_INVALID_ARGUMENT, "Solo se arrastra un cuerpo que se mueve.");
  // El ancla no entra en el mundo (no choca con nada): solo sostiene el resorte, como en los ejemplos de Jolt.
  Body* anchor = world->Bodies().CreateBody(BodyCreationSettings(new SphereShape(1.0f), R(point), Quat::sIdentity(), EMotionType::Static, Layers::Ghost));
  if (anchor == nullptr) return Fail(UJ_OPERATION_FAILED, "No cabe el ancla del arrastre.");
  DistanceConstraintSettings s;
  s.mPoint1 = s.mPoint2 = R(point);
  s.mMinDistance = s.mMaxDistance = 0;
  s.mLimitsSpringSettings.mFrequency = frequency;
  s.mLimitsSpringSettings.mDamping = damping;
  BodyLockWrite lock(world->system.GetBodyLockInterfaceNoLock(), id);
  Ref<TwoBodyConstraint> c = s.Create(*anchor, lock.GetBody());
  world->system.AddConstraint(c);
  world->Bodies().ActivateBody(id);
  Drag d;
  d.anchor = anchor;
  d.constraint = c;
  d.body = id;
  for (size_t i = 0; i < world->drags.size(); i++)
    if (world->drags[i].anchor == nullptr)
    {
      world->drags[i] = d;
      *drag = int(i);
      return UJ_OK;
    }
  world->drags.push_back(d);
  *drag = int(world->drags.size()) - 1;
  return UJ_OK;
}

UJ_API int uj_drag_move(uj_world* world, int drag, const float* target, float dt)
{
  if (world == nullptr || drag < 0 || drag >= int(world->drags.size()) || world->drags[size_t(drag)].anchor == nullptr || !Finite(target, 3) ||
      !std::isfinite(dt) || dt <= 0)
    return Fail(UJ_INVALID_ARGUMENT, "Arrastre no válido.");
  Drag& d = world->drags[size_t(drag)];
  d.anchor->SetPositionAndRotationInternal(R(target), Quat::sIdentity());
  world->Bodies().ActivateBody(d.body);
  return UJ_OK;
}

UJ_API int uj_drag_end(uj_world* world, int drag)
{
  if (world == nullptr || drag < 0 || drag >= int(world->drags.size()) || world->drags[size_t(drag)].anchor == nullptr)
    return Fail(UJ_INVALID_ARGUMENT, "Arrastre no válido.");
  Drag& d = world->drags[size_t(drag)];
  world->system.RemoveConstraint(d.constraint);
  world->Bodies().DestroyBody(d.anchor->GetID());
  d = Drag();
  return UJ_OK;
}

UJ_API int uj_raycast(uj_world* world, const float* origin, const float* direction, int* body, float* fraction, float* normal)
{
  if (world == nullptr || !Finite(origin, 3) || !Finite(direction, 3) || body == nullptr || fraction == nullptr || normal == nullptr)
    return Fail(UJ_INVALID_ARGUMENT, "Rayo no válido.");
  RRayCast ray(R(origin), V(direction, kL));
  RayCastResult hit;
  *body = -1;
  *fraction = 1;
  normal[0] = normal[1] = normal[2] = 0;
  if (!world->system.GetNarrowPhaseQueryNoLock().CastRay(ray, hit)) return UJ_OK;
  BodyLockRead lock(world->system.GetBodyLockInterfaceNoLock(), hit.mBodyID);
  if (!lock.Succeeded()) return UJ_OK;
  const Body& b = lock.GetBody();
  *body = int(IndexOf(b));
  *fraction = hit.mFraction;
  Out3(b.GetWorldSpaceSurfaceNormal(hit.mSubShapeID2, ray.GetPointOnRay(hit.mFraction)), normal);
  return UJ_OK;
}

}  // extern "C"
