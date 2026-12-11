// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Envoltorio C de Open CASCADE para Unicomp (ver unicomp_occt.h). Compilado con /EHa: un acceso indebido llega como excepción.
#define UNICOMP_OCCT_BUILD
#include "unicomp_occt.h"

#include <windows.h>
#include <eh.h>

#include <cmath>
#include <cstdio>
#include <cstring>
#include <initializer_list>
#include <mutex>
#include <new>
#include <string>
#include <vector>

#include <STEPCAFControl_Reader.hxx>
#include <STEPCAFControl_Writer.hxx>
#include <Quantity_Color.hxx>
#include <TDataStd_Name.hxx>
#include <TDataStd_TreeNode.hxx>
#include <TDocStd_Document.hxx>
#include <TopoDS_Shell.hxx>
#include <TopoDS_Solid.hxx>
#include <XCAFApp_Application.hxx>
#include <XCAFDoc.hxx>
#include <XCAFDoc_ColorTool.hxx>
#include <XCAFDoc_DocumentTool.hxx>
#include <XCAFDoc_MaterialTool.hxx>
#include <XCAFDoc_ShapeTool.hxx>
#include <BRepAdaptor_CompCurve.hxx>
#include <BRepAdaptor_Curve.hxx>
#include <BRepLib_FindSurface.hxx>
#include <GeomAPI_PointsToBSpline.hxx>
#include <Geom_BSplineCurve.hxx>
#include <Geom_Plane.hxx>
#include <NCollection_Array1.hxx>
#include <BRepBuilderAPI_MakeVertex.hxx>
#include <BRepLib.hxx>
#include <GCPnts_QuasiUniformDeflection.hxx>
#include <HLRAlgo_Projector.hxx>
#include <HLRBRep_Algo.hxx>
#include <HLRBRep_HLRToShape.hxx>
#include <BRepOffsetAPI_MakePipeShell.hxx>
#include <BRepOffsetAPI_ThruSections.hxx>
#include <BRepTools_WireExplorer.hxx>
#include <Geom2d_Line.hxx>
#include <Geom_ConicalSurface.hxx>
#include <Geom_CylindricalSurface.hxx>
#include <Law_Interpol.hxx>
#include <Law_Linear.hxx>
#include <BRepAdaptor_Surface.hxx>
#include <BRepBuilderAPI_MakeEdge.hxx>
#include <BRepBuilderAPI_MakeWire.hxx>
#include <BRepClass3d_SolidClassifier.hxx>
#include <BRepExtrema_DistShapeShape.hxx>
#include <BRepGProp_Face.hxx>
#include <BRepOffsetAPI_DraftAngle.hxx>
#include <BRepOffset_MakeOffset.hxx>
#include <BRepPrimAPI_MakeHalfSpace.hxx>
#include <BRepTools.hxx>
#include <BRep_Builder.hxx>
#include <GeomAPI_ProjectPointOnSurf.hxx>
#include <Geom_Surface.hxx>
#include <IntCurvesFace_ShapeIntersector.hxx>
#include <NCollection_DataMap.hxx>
#include <NCollection_IndexedDataMap.hxx>
#include <NCollection_Map.hxx>
#include <ShapeFix_Face.hxx>
#include <TopoDS_Compound.hxx>
#include <ElSLib.hxx>
#include <gp_Circ.hxx>
#include <gp_Cone.hxx>
#include <gp_Cylinder.hxx>
#include <gp_Lin.hxx>
#include <gp_Pln.hxx>
#include <gp_Sphere.hxx>
#include <gp_Torus.hxx>
#include <algorithm>
#include <sstream>
#include <BRepAlgoAPI_Common.hxx>
#include <BRepAlgoAPI_Cut.hxx>
#include <BRepAlgoAPI_Fuse.hxx>
#include <BRepBndLib.hxx>
#include <BRepBuilderAPI_Copy.hxx>
#include <BRepBuilderAPI_MakeFace.hxx>
#include <BRepBuilderAPI_MakePolygon.hxx>
#include <BRepBuilderAPI_Transform.hxx>
#include <BRepCheck_Analyzer.hxx>
#include <BRepFilletAPI_MakeChamfer.hxx>
#include <BRepFilletAPI_MakeFillet.hxx>
#include <BRepGProp.hxx>
#include <BRepLib_ToolTriangulatedShape.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRepOffsetAPI_MakeThickSolid.hxx>
#include <BRepPrimAPI_MakeBox.hxx>
#include <BRepPrimAPI_MakeCylinder.hxx>
#include <BRepPrimAPI_MakePrism.hxx>
#include <BRepPrimAPI_MakeRevol.hxx>
#include <BRepPrimAPI_MakeSphere.hxx>
#include <BRep_Tool.hxx>
#include <Bnd_Box.hxx>
#include <DESTEP_Parameters.hxx>
#include <GProp_GProps.hxx>
#include <NCollection_IndexedMap.hxx>
#include <NCollection_List.hxx>
#include <Poly_Triangulation.hxx>
#include <STEPControl_Reader.hxx>
#include <STEPControl_Writer.hxx>
#include <Standard_Failure.hxx>
#include <Standard_Version.hxx>
#include <TopExp.hxx>
#include <TopExp_Explorer.hxx>
#include <TopTools_ShapeMapHasher.hxx>
#include <TopoDS.hxx>
#include <TopoDS_Shape.hxx>
#include <gp_Ax1.hxx>
#include <gp_Ax2.hxx>
#include <gp_Trsf.hxx>

namespace
{
using ShapeMap = NCollection_IndexedMap<TopoDS_Shape, TopTools_ShapeMapHasher>;

thread_local std::string lastError;

struct SystemException
{
  unsigned int code;
};

void __cdecl translateSystemException(unsigned int code, EXCEPTION_POINTERS*)
{
  throw SystemException{code};
}

// El traductor de SEH es por hilo: se pone al entrar y se devuelve el anterior al salir, para no tocar el del proceso.
struct ScopedTranslator
{
  _se_translator_function previous;
  ScopedTranslator() : previous(_set_se_translator(translateSystemException)) {}
  ~ScopedTranslator() { _set_se_translator(previous); }
  ScopedTranslator(const ScopedTranslator&) = delete;
  ScopedTranslator& operator=(const ScopedTranslator&) = delete;
};

int fail(int status, const std::string& message)
{
  lastError = message;
  return status;
}

template <class F> int guarded(F&& body)
{
  ScopedTranslator translator;
  try
  {
    lastError.clear();
    return body();
  }
  catch (const Standard_Failure& e)
  {
    return fail(UO_OPERATION_FAILED, std::string(e.ExceptionType()) + ": " + e.what());
  }
  catch (const std::bad_alloc&)
  {
    return fail(UO_OUT_OF_MEMORY, "sin memoria");
  }
  catch (const SystemException& e)
  {
    char text[64];
    std::snprintf(text, sizeof(text), "excepción del sistema 0x%08X", e.code);
    return fail(UO_CRASH, text);
  }
  catch (const std::exception& e)
  {
    return fail(UO_UNKNOWN, e.what());
  }
  catch (...)
  {
    return fail(UO_UNKNOWN, "excepción desconocida");
  }
}

TopoDS_Shape* asShape(int64_t handle)
{
  return reinterpret_cast<TopoDS_Shape*>(handle);
}

int emit(const TopoDS_Shape& shape, int64_t* result, bool validate = true)
{
  if (shape.IsNull())
    return fail(UO_INVALID_RESULT, "la operación dio una forma vacía");
  if (validate && !BRepCheck_Analyzer(shape).IsValid())
    return fail(UO_INVALID_RESULT, "la operación dio un sólido no válido");
  *result = reinterpret_cast<int64_t>(new TopoDS_Shape(shape));
  return UO_OK;
}

// Todo el modelo cabe en ±10 km. Fuera de eso (o con NaN e infinitos) OCCT puede recurrir sin fin y desbordar la pila,
// que no se puede contener: se rechaza en la frontera.
constexpr double Limit = 1e7;

bool positive(double value)
{
  return value > 0 && value <= Limit;
}

bool coordinates(std::initializer_list<double> values)
{
  for (double v : values)
    if (!(v >= -Limit && v <= Limit)) return false;
  return true;
}

// Dirección usable: finita y de longitud no nula.
bool direction(double x, double y, double z)
{
  return coordinates({x, y, z}) && x * x + y * y + z * z > 1e-18;
}

TopAbs_ShapeEnum toTopAbs(int kind)
{
  switch (kind)
  {
    case UO_SOLID: return TopAbs_SOLID;
    case UO_FACE: return TopAbs_FACE;
    case UO_EDGE: return TopAbs_EDGE;
    case UO_VERTEX: return TopAbs_VERTEX;
    case UO_SHELL: return TopAbs_SHELL;
    case UO_WIRE: return TopAbs_WIRE;
    default: return TopAbs_SHAPE;
  }
}

int copyString(const std::string& text, char* buffer, int capacity, int* length)
{
  if (length)
    *length = static_cast<int>(text.size());
  if (!buffer || capacity <= static_cast<int>(text.size()))
    return UO_BUFFER_TOO_SMALL;
  std::memcpy(buffer, text.c_str(), text.size() + 1);
  return UO_OK;
}

// El lector y el escritor de STEP registran estado global (controladores, unidades): se usan de uno en uno.
std::mutex stepMutex;

struct Mesh
{
  std::vector<float> positions;
  std::vector<float> normals;
  std::vector<int> indices;
  std::vector<int> triangleFaces;
};
} // namespace

extern "C" {

UO_API int uo_api_version(void)
{
  return UO_API_VERSION;
}

UO_API int uo_occt_version(char* buffer, int capacity)
{
  return copyString(OCC_VERSION_COMPLETE, buffer, capacity, nullptr);
}

UO_API int uo_last_error(char* buffer, int capacity, int* length)
{
  return copyString(lastError, buffer, capacity, length);
}

UO_API void uo_shape_free(int64_t shape)
{
  ScopedTranslator translator;
  try { delete asShape(shape); }
  catch (...) {}
}

UO_API int uo_shape_copy(int64_t shape, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!shape || !result) return fail(UO_INVALID_ARGUMENT, "asa nula");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(BRepBuilderAPI_Copy(*asShape(shape)).Shape()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_make_box(double x, double y, double z, double dx, double dy, double dz, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!result || !coordinates({x, y, z}) || !positive(dx) || !positive(dy) || !positive(dz)) return fail(UO_INVALID_ARGUMENT, "las medidas de la caja tienen que ser positivas");
    return emit(BRepPrimAPI_MakeBox(gp_Pnt(x, y, z), dx, dy, dz).Shape(), result);
  });
}

UO_API int uo_make_cylinder(double px, double py, double pz, double ax, double ay, double az, double radius, double height, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!result || !coordinates({px, py, pz}) || !direction(ax, ay, az) || !positive(radius) || !positive(height)) return fail(UO_INVALID_ARGUMENT, "el radio y la altura tienen que ser positivos");
    gp_Ax2 axis(gp_Pnt(px, py, pz), gp_Dir(ax, ay, az));
    return emit(BRepPrimAPI_MakeCylinder(axis, radius, height).Shape(), result);
  });
}

UO_API int uo_make_sphere(double cx, double cy, double cz, double radius, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!result || !coordinates({cx, cy, cz}) || !positive(radius)) return fail(UO_INVALID_ARGUMENT, "el radio tiene que ser positivo");
    return emit(BRepPrimAPI_MakeSphere(gp_Pnt(cx, cy, cz), radius).Shape(), result);
  });
}

UO_API int uo_make_polygon_face(const double* xyz, int count, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!xyz || !result || count < 3) return fail(UO_INVALID_ARGUMENT, "un polígono necesita al menos 3 puntos");
    BRepBuilderAPI_MakePolygon polygon;
    for (int i = 0; i < count; ++i)
    {
      if (!coordinates({xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]})) return fail(UO_INVALID_ARGUMENT, "punto del polígono fuera de rango");
      polygon.Add(gp_Pnt(xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]));
    }
    polygon.Close();
    if (!polygon.IsDone()) return fail(UO_OPERATION_FAILED, "el polígono tiene puntos repetidos o alineados");
    BRepBuilderAPI_MakeFace face(polygon.Wire(), true);
    if (!face.IsDone()) return fail(UO_OPERATION_FAILED, "el polígono no es plano");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(face.Shape()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_boolean(int op, int64_t a, int64_t b, int64_t* result)
{
  return uo_boolean2(op, a, b, result, nullptr);
}

UO_API int uo_prism(int64_t profile, double dx, double dy, double dz, int64_t* result)
{
  return uo_prism2(profile, dx, dy, dz, result, nullptr);
}

UO_API int uo_revolve(int64_t profile, double px, double py, double pz, double ax, double ay, double az, double angle, int64_t* result)
{
  return uo_revolve2(profile, px, py, pz, ax, ay, az, angle, result, nullptr);
}

UO_API int uo_fillet(int64_t shape, const int* edges, int count, double radius, int64_t* result)
{
  return uo_fillet2(shape, edges, count, radius, radius, result, nullptr);
}

UO_API int uo_chamfer(int64_t shape, const int* edges, int count, double distance, int64_t* result)
{
  return uo_chamfer2(shape, edges, count, 0, distance, distance, result, nullptr);
}

UO_API int uo_shell(int64_t shape, const int* faces, int count, double thickness, int64_t* result)
{
  return uo_shell2(shape, faces, count, thickness, nullptr, nullptr, 0, result, nullptr);
}

UO_API int uo_transform(int64_t shape, const double* m, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!shape || !m || !result) return fail(UO_INVALID_ARGUMENT, "asa o matriz nula");
    for (int i = 0; i < 12; ++i)
      if (!coordinates({m[i]})) return fail(UO_INVALID_ARGUMENT, "matriz con valores fuera de rango");
    gp_Trsf trsf;
    trsf.SetValues(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11]);
    return emit(BRepBuilderAPI_Transform(*asShape(shape), trsf, true).Shape(), result);
  });
}

UO_API int uo_count(int64_t shape, int kind, int* count)
{
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind);
    if (!shape || !count || type == TopAbs_SHAPE) return fail(UO_INVALID_ARGUMENT, "asa o tipo no válido");
    ShapeMap map;
    TopExp::MapShapes(*asShape(shape), type, map);
    *count = map.Extent();
    return static_cast<int>(UO_OK);
  });
}

static void writeBox(const TopoDS_Shape& shape, double* box)
{
  Bnd_Box bounds;
  BRepBndLib::AddOptimal(shape, bounds, false, false);
  bounds.Get(box[0], box[1], box[2], box[3], box[4], box[5]);
}

UO_API int uo_bounds(int64_t shape, double* box6)
{
  return guarded([&] {
    if (!shape || !box6) return fail(UO_INVALID_ARGUMENT, "asa nula");
    writeBox(*asShape(shape), box6);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_subshape_bounds(int64_t shape, int kind, int index, double* box6)
{
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind);
    if (!shape || !box6 || type == TopAbs_SHAPE) return fail(UO_INVALID_ARGUMENT, "asa o tipo no válido");
    ShapeMap map;
    TopExp::MapShapes(*asShape(shape), type, map);
    if (index < 1 || index > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    writeBox(map(index), box6);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_is_valid(int64_t shape, int* valid)
{
  return guarded([&] {
    if (!shape || !valid) return fail(UO_INVALID_ARGUMENT, "asa nula");
    *valid = BRepCheck_Analyzer(*asShape(shape)).IsValid() ? 1 : 0;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_mass_properties(int64_t shape, double* v)
{
  return guarded([&] {
    if (!shape || !v) return fail(UO_INVALID_ARGUMENT, "asa nula");
    GProp_GProps volume, surface;
    BRepGProp::VolumeProperties(*asShape(shape), volume);
    BRepGProp::SurfaceProperties(*asShape(shape), surface);
    gp_Pnt center = volume.CentreOfMass();
    gp_Mat inertia = volume.MatrixOfInertia();
    double values[11] = {volume.Mass(), surface.Mass(), center.X(), center.Y(), center.Z(),
                         inertia(1, 1), inertia(2, 2), inertia(3, 3), inertia(1, 2), inertia(1, 3), inertia(2, 3)};
    std::memcpy(v, values, sizeof(values));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_mesh_create(int64_t shape, double linear, double angular, int64_t* mesh, int* vertexCount, int* triangleCount)
{
  if (mesh) *mesh = 0;
  return guarded([&] {
    if (!shape || !mesh || !vertexCount || !triangleCount || !positive(linear) || !positive(angular)) return fail(UO_INVALID_ARGUMENT, "la teselación necesita desviaciones positivas");
    // Se tesela una copia: la triangulación se guarda en la forma y la entrada no se toca.
    TopoDS_Shape copy = BRepBuilderAPI_Copy(*asShape(shape)).Shape();
    BRepMesh_IncrementalMesh mesher(copy, linear, false, angular, false);
    if (!mesher.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo teselar");
    auto result = new Mesh();
    ShapeMap faces;
    TopExp::MapShapes(copy, TopAbs_FACE, faces);
    for (int f = 1; f <= faces.Extent(); ++f)
    {
      const TopoDS_Face& face = TopoDS::Face(faces(f));
      TopLoc_Location location;
      occ::handle<Poly_Triangulation> tris = BRep_Tool::Triangulation(face, location);
      if (tris.IsNull()) continue;
      if (!tris->HasNormals()) BRepLib_ToolTriangulatedShape::ComputeNormals(face, tris);
      const gp_Trsf& trsf = location.Transformation();
      const bool reversed = face.Orientation() == TopAbs_REVERSED;
      const int base = static_cast<int>(result->positions.size() / 3);
      for (int n = 1; n <= tris->NbNodes(); ++n)
      {
        gp_Pnt p = tris->Node(n).Transformed(trsf);
        gp_Dir d = tris->Normal(n).Transformed(trsf);
        if (reversed) d.Reverse();
        result->positions.insert(result->positions.end(), {static_cast<float>(p.X()), static_cast<float>(p.Y()), static_cast<float>(p.Z())});
        result->normals.insert(result->normals.end(), {static_cast<float>(d.X()), static_cast<float>(d.Y()), static_cast<float>(d.Z())});
      }
      for (int t = 1; t <= tris->NbTriangles(); ++t)
      {
        int a, b, c;
        tris->Triangle(t).Get(a, b, c);
        if (reversed) std::swap(b, c);
        result->indices.insert(result->indices.end(), {base + a - 1, base + b - 1, base + c - 1});
        result->triangleFaces.push_back(f);
      }
    }
    *vertexCount = static_cast<int>(result->positions.size() / 3);
    *triangleCount = static_cast<int>(result->triangleFaces.size());
    *mesh = reinterpret_cast<int64_t>(result);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_mesh_read(int64_t mesh, float* positions, float* normals, int* indices, int* triangleFaces)
{
  return guarded([&] {
    auto m = reinterpret_cast<Mesh*>(mesh);
    if (!m || !positions || !normals || !indices || !triangleFaces) return fail(UO_INVALID_ARGUMENT, "asa o búfer nulo");
    std::memcpy(positions, m->positions.data(), m->positions.size() * sizeof(float));
    std::memcpy(normals, m->normals.data(), m->normals.size() * sizeof(float));
    std::memcpy(indices, m->indices.data(), m->indices.size() * sizeof(int));
    std::memcpy(triangleFaces, m->triangleFaces.data(), m->triangleFaces.size() * sizeof(int));
    return static_cast<int>(UO_OK);
  });
}

UO_API void uo_mesh_free(int64_t mesh)
{
  delete reinterpret_cast<Mesh*>(mesh);
}

UO_API int uo_step_write(int64_t shape, const char* path, int schema)
{
  return guarded([&] {
    if (!shape || !path || (schema != UO_STEP_AP214 && schema != UO_STEP_AP242)) return fail(UO_INVALID_ARGUMENT, "asa, ruta o esquema no válido");
    std::lock_guard<std::mutex> lock(stepMutex);
    DESTEP_Parameters parameters;
    parameters.WriteSchema = schema == UO_STEP_AP242 ? DESTEP_Parameters::WriteMode_StepSchema_AP242DIS : DESTEP_Parameters::WriteMode_StepSchema_AP214IS;
    STEPControl_Writer writer;
    if (writer.Transfer(*asShape(shape), STEPControl_AsIs, parameters) != IFSelect_RetDone) return fail(UO_OPERATION_FAILED, "no se pudo traducir la forma a STEP");
    if (writer.Write(path) != IFSelect_RetDone) return fail(UO_IO_ERROR, std::string("no se pudo escribir ") + path);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_step_read(const char* path, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!path || !result) return fail(UO_INVALID_ARGUMENT, "ruta nula");
    std::lock_guard<std::mutex> lock(stepMutex);
    STEPControl_Reader reader;
    if (reader.ReadFile(path) != IFSelect_RetDone) return fail(UO_IO_ERROR, std::string("no se pudo leer ") + path + " como STEP");
    if (reader.TransferRoots() == 0) return fail(UO_INVALID_RESULT, "el STEP no tiene formas");
    // Lo importado se acepta tal cual: un STEP de fabricante con defectos leves se repara después (C8), no se rechaza.
    return emit(reader.OneShape(), result, false);
  });
}

UO_API int uo_debug_crash(void)
{
  return guarded([&] {
    volatile int* nowhere = nullptr;
    *nowhere = 42;
    return static_cast<int>(UO_OK);
  });
}

} // extern "C"

// ---- API 2: la pieza paramétrica (ronda C2) ----
namespace
{
using ShapeList = NCollection_List<TopoDS_Shape>;
using ShapeListMap = NCollection_DataMap<TopoDS_Shape, ShapeList, TopTools_ShapeMapHasher>;

// Lo que una operación hizo con cada vértice, arista y cara de sus entradas; se guarda al terminar porque el algoritmo de OCCT no sobrevive a la llamada.
struct History
{
  ShapeListMap modified, generated;
  NCollection_Map<TopoDS_Shape, TopTools_ShapeMapHasher> deleted;
  ShapeList first, last;
};

ShapeMap mapOf(const TopoDS_Shape& shape, TopAbs_ShapeEnum type)
{
  ShapeMap map;
  TopExp::MapShapes(shape, type, map);
  return map;
}

template <class Algo, class List> History* recordAll(Algo& algo, const List& arguments)
{
  auto h = new History();
  for (const TopoDS_Shape* argument : arguments)
  {
    for (TopAbs_ShapeEnum type : {TopAbs_VERTEX, TopAbs_EDGE, TopAbs_FACE})
    {
      ShapeMap map = mapOf(*argument, type);
      for (int i = 1; i <= map.Extent(); ++i)
      {
        const TopoDS_Shape& s = map(i);
        // Algunos algoritmos no saben responder por ciertos tipos: lo que lanza se da por «sin rastro».
        try { if (algo.IsDeleted(s)) h->deleted.Add(s); } catch (const Standard_Failure&) {}
        try { const ShapeList& m = algo.Modified(s); if (!m.IsEmpty()) h->modified.Bind(s, m); } catch (const Standard_Failure&) {}
        try { const ShapeList& g = algo.Generated(s); if (!g.IsEmpty()) h->generated.Bind(s, g); } catch (const Standard_Failure&) {}
      }
    }
  }
  return h;
}

template <class Algo> History* record(Algo& algo, std::initializer_list<const TopoDS_Shape*> arguments)
{
  return recordAll(algo, arguments);
}

int emitWithHistory(const TopoDS_Shape& shape, int64_t* result, History* h, int64_t* history)
{
  int status = emit(shape, result);
  if (status != UO_OK || !history) { delete h; return status; }
  *history = reinterpret_cast<int64_t>(h);
  return UO_OK;
}

void writeIndices(const ShapeMap& output, const ShapeList& shapes, int* out, int capacity, int* count)
{
  int n = 0;
  std::vector<int> seen;
  for (ShapeList::Iterator it(shapes); it.More(); it.Next())
  {
    int index = output.FindIndex(it.Value());
    if (index == 0 || std::find(seen.begin(), seen.end(), index) != seen.end()) continue;
    seen.push_back(index);
    if (n < capacity) out[n] = index;
    ++n;
  }
  *count = n;
}

gp_Pnt point(const double* v) { return gp_Pnt(v[0], v[1], v[2]); }

// La arista de un tramo de perfil o trayectoria (7 valores: tipo y datos, ver uo_make_profile) en el plano de `axes`.
int segmentEdge(const gp_Ax3& axes, const double* s, TopoDS_Edge& edge)
{
  gp_Pln plane(axes);
  auto at = [&](double u, double v) { return ElSLib::Value(u, v, plane); };
  for (int i = 1; i < 7; ++i)
    if (!coordinates({s[i]})) return fail(UO_INVALID_ARGUMENT, "tramo fuera de rango");
  int type = static_cast<int>(s[0]);
  if (type == 0)
  {
    if (at(s[1], s[2]).Distance(at(s[3], s[4])) < 1e-7) return fail(UO_INVALID_ARGUMENT, "una línea del perfil tiene largo nulo");
    edge = BRepBuilderAPI_MakeEdge(at(s[1], s[2]), at(s[3], s[4])).Edge();
  }
  else if (type == 1)
  {
    gp_Pnt c = at(s[5], s[6]), a = at(s[1], s[2]);
    double r = c.Distance(a);
    if (r < 1e-7) return fail(UO_INVALID_ARGUMENT, "un arco del perfil tiene radio nulo");
    gp_Circ circle(gp_Ax2(c, axes.Direction(), gp_Dir(gp_Vec(c, a))), r);
    edge = BRepBuilderAPI_MakeEdge(circle, a, at(s[3], s[4])).Edge();
  }
  else if (type == 2)
  {
    if (!positive(s[3])) return fail(UO_INVALID_ARGUMENT, "una circunferencia del perfil tiene radio nulo");
    edge = BRepBuilderAPI_MakeEdge(gp_Circ(gp_Ax2(at(s[1], s[2]), axes.Direction(), axes.XDirection()), s[3])).Edge();
  }
  else return fail(UO_INVALID_ARGUMENT, "tipo de tramo desconocido");
  return UO_OK;
}
} // namespace

extern "C" {

UO_API void uo_history_free(int64_t history)
{
  ScopedTranslator translator;
  try { delete reinterpret_cast<History*>(history); }
  catch (...) {}
}

UO_API int uo_history_modified(int64_t history, int64_t input, int kind, int index, int64_t output, int* relation, int* out, int capacity, int* count)
{
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind);
    if (!history || !input || !output || !relation || !count || (capacity > 0 && !out) || type == TopAbs_SHAPE) return fail(UO_INVALID_ARGUMENT, "argumentos del historial");
    auto h = reinterpret_cast<History*>(history);
    ShapeMap in = mapOf(*asShape(input), type);
    if (index < 1 || index > in.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    const TopoDS_Shape& s = in(index);
    ShapeMap outMap = mapOf(*asShape(output), type);
    *count = 0;
    int same = outMap.FindIndex(s);
    if (h->modified.IsBound(s))
    {
      *relation = 1;
      writeIndices(outMap, h->modified(s), out, capacity, count);
      if (*count == 0) *relation = 2;
    }
    else if (same != 0)
    {
      *relation = 0;
      if (capacity > 0) out[0] = same;
      *count = 1;
    }
    else *relation = h->deleted.Contains(s) ? 2 : 3;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_history_generated(int64_t history, int64_t input, int kind, int index, int64_t output, int out_kind, int* out, int capacity, int* count)
{
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind), outType = toTopAbs(out_kind);
    if (!history || !input || !output || !count || (capacity > 0 && !out) || type == TopAbs_SHAPE || outType == TopAbs_SHAPE) return fail(UO_INVALID_ARGUMENT, "argumentos del historial");
    auto h = reinterpret_cast<History*>(history);
    ShapeMap in = mapOf(*asShape(input), type);
    if (index < 1 || index > in.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    *count = 0;
    if (h->generated.IsBound(in(index))) writeIndices(mapOf(*asShape(output), outType), h->generated(in(index)), out, capacity, count);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_history_caps(int64_t history, int64_t output, int which, int* out, int capacity, int* count)
{
  return guarded([&] {
    if (!history || !output || !count || (capacity > 0 && !out)) return fail(UO_INVALID_ARGUMENT, "argumentos del historial");
    auto h = reinterpret_cast<History*>(history);
    ShapeList faces;
    for (ShapeList::Iterator it(which == 0 ? h->first : h->last); it.More(); it.Next())
      for (TopExp_Explorer e(it.Value(), TopAbs_FACE); e.More(); e.Next()) faces.Append(e.Current());
    writeIndices(mapOf(*asShape(output), TopAbs_FACE), faces, out, capacity, count);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_boolean2(int op, int64_t a, int64_t b, int64_t* result, int64_t* history)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  if (history) *history = 0;
  return guarded([&] {
    if (!a || !b || !result || op < UO_FUSE || op > UO_COMMON) return fail(UO_INVALID_ARGUMENT, "argumentos de la booleana");
    const TopoDS_Shape& left = *asShape(a);
    const TopoDS_Shape& right = *asShape(b);
    auto run = [&](auto& algo) {
      if (algo.HasErrors()) return fail(UO_OPERATION_FAILED, "la booleana no se pudo calcular");
      return emitWithHistory(algo.Shape(), result, history ? record(algo, {&left, &right}) : nullptr, history);
    };
    if (op == UO_FUSE) { BRepAlgoAPI_Fuse algo(left, right); return run(algo); }
    if (op == UO_CUT) { BRepAlgoAPI_Cut algo(left, right); return run(algo); }
    BRepAlgoAPI_Common algo(left, right);
    return run(algo);
  });
}

UO_API int uo_prism2(int64_t profile, double dx, double dy, double dz, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!profile || !result || !direction(dx, dy, dz)) return fail(UO_INVALID_ARGUMENT, "la extrusión necesita un perfil y una dirección no nula");
    const TopoDS_Shape& base = *asShape(profile);
    BRepPrimAPI_MakePrism prism(base, gp_Vec(dx, dy, dz));
    if (!prism.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo extruir el perfil");
    History* h = nullptr;
    if (history)
    {
      h = record(prism, {&base});
      for (TopExp_Explorer e(base, TopAbs_FACE); e.More(); e.Next())
      {
        h->first.Append(prism.FirstShape(e.Current()));
        h->last.Append(prism.LastShape(e.Current()));
      }
    }
    return emitWithHistory(prism.Shape(), result, h, history);
  });
}

UO_API int uo_revolve2(int64_t profile, double px, double py, double pz, double ax, double ay, double az, double angle, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!profile || !result || !coordinates({px, py, pz}) || !direction(ax, ay, az) || !(angle > 0) || angle > 2 * 3.14159265358979323846 + 1e-12) return fail(UO_INVALID_ARGUMENT, "la revolución necesita un perfil y un ángulo entre 0 y 2π");
    const TopoDS_Shape& base = *asShape(profile);
    BRepPrimAPI_MakeRevol revol(base, gp_Ax1(gp_Pnt(px, py, pz), gp_Dir(ax, ay, az)), angle);
    if (!revol.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer la revolución");
    History* h = nullptr;
    if (history)
    {
      h = record(revol, {&base});
      for (TopExp_Explorer e(base, TopAbs_FACE); e.More(); e.Next())
      {
        h->first.Append(revol.FirstShape(e.Current()));
        h->last.Append(revol.LastShape(e.Current()));
      }
    }
    return emitWithHistory(revol.Shape(), result, h, history);
  });
}

UO_API int uo_fillet2(int64_t shape, const int* edges, int count, double r1, double r2, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!shape || !edges || count < 1 || !result || !positive(r1) || !positive(r2)) return fail(UO_INVALID_ARGUMENT, "el redondeo necesita aristas y un radio positivo");
    const TopoDS_Shape& base = *asShape(shape);
    ShapeMap map = mapOf(base, TopAbs_EDGE);
    BRepFilletAPI_MakeFillet fillet(base);
    for (int i = 0; i < count; ++i)
    {
      if (edges[i] < 1 || edges[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de arista fuera de rango");
      if (r1 == r2) fillet.Add(r1, TopoDS::Edge(map(edges[i])));
      else fillet.Add(r1, r2, TopoDS::Edge(map(edges[i])));
    }
    fillet.Build();
    if (!fillet.IsDone()) return fail(UO_OPERATION_FAILED, "el redondeo no cabe en las aristas elegidas");
    return emitWithHistory(fillet.Shape(), result, history ? record(fillet, {&base}) : nullptr, history);
  });
}

UO_API int uo_chamfer2(int64_t shape, const int* edges, int count, int mode, double d1, double d2, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!shape || !edges || count < 1 || !result || !positive(d1) || mode < 0 || mode > 2 || (mode > 0 && !positive(d2))) return fail(UO_INVALID_ARGUMENT, "el chaflán necesita aristas y distancias positivas");
    const TopoDS_Shape& base = *asShape(shape);
    ShapeMap map = mapOf(base, TopAbs_EDGE);
    NCollection_IndexedDataMap<TopoDS_Shape, ShapeList, TopTools_ShapeMapHasher> faces;
    TopExp::MapShapesAndAncestors(base, TopAbs_EDGE, TopAbs_FACE, faces);
    BRepFilletAPI_MakeChamfer chamfer(base);
    for (int i = 0; i < count; ++i)
    {
      if (edges[i] < 1 || edges[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de arista fuera de rango");
      const TopoDS_Edge& edge = TopoDS::Edge(map(edges[i]));
      if (mode == 0) { chamfer.Add(d1, edge); continue; }
      const ShapeList& adjacent = faces.FindFromKey(edge);
      if (adjacent.IsEmpty()) return fail(UO_INVALID_ARGUMENT, "la arista no tiene caras");
      const TopoDS_Face& face = TopoDS::Face(adjacent.First());
      if (mode == 1) chamfer.Add(d1, d2, edge, face);
      else chamfer.AddDA(d1, d2, edge, face);
    }
    chamfer.Build();
    if (!chamfer.IsDone()) return fail(UO_OPERATION_FAILED, "el chaflán no cabe en las aristas elegidas");
    return emitWithHistory(chamfer.Shape(), result, history ? record(chamfer, {&base}) : nullptr, history);
  });
}

UO_API int uo_shell2(int64_t shape, const int* faces, int count, double thickness, const int* face_index, const double* face_thickness, int face_count, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!shape || (count > 0 && !faces) || count < 0 || !result || !positive(std::abs(thickness)) || face_count < 0 || (face_count > 0 && (!face_index || !face_thickness)))
      return fail(UO_INVALID_ARGUMENT, "el vaciado necesita un espesor no nulo");
    const TopoDS_Shape& base = *asShape(shape);
    ShapeMap map = mapOf(base, TopAbs_FACE);
    BRepOffset_MakeOffset offset;
    offset.Initialize(base, -thickness, 1e-3, BRepOffset_Skin, false, false, GeomAbs_Arc, false, false);
    for (int i = 0; i < count; ++i)
    {
      if (faces[i] < 1 || faces[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de cara fuera de rango");
      offset.AddFace(TopoDS::Face(map(faces[i])));
    }
    for (int i = 0; i < face_count; ++i)
    {
      if (face_index[i] < 1 || face_index[i] > map.Extent() || !positive(std::abs(face_thickness[i]))) return fail(UO_INVALID_ARGUMENT, "espesor de cara no válido");
      offset.SetOffsetOnFace(TopoDS::Face(map(face_index[i])), -face_thickness[i]);
    }
    offset.MakeThickSolid();
    if (!offset.IsDone()) return fail(UO_OPERATION_FAILED, "el vaciado no se pudo hacer con ese espesor");
    return emitWithHistory(offset.Shape(), result, history ? record(offset, {&base}) : nullptr, history);
  });
}

UO_API int uo_draft(int64_t shape, const int* faces, int count, double dx, double dy, double dz, double angle, double px, double py, double pz, double nx, double ny, double nz, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!shape || !faces || count < 1 || !result || !direction(dx, dy, dz) || !direction(nx, ny, nz) || !coordinates({px, py, pz}) || !(std::abs(angle) < 1.5))
      return fail(UO_INVALID_ARGUMENT, "la salida necesita caras, dirección, plano neutro y un ángulo menor de 85°");
    const TopoDS_Shape& base = *asShape(shape);
    ShapeMap map = mapOf(base, TopAbs_FACE);
    BRepOffsetAPI_DraftAngle draft(base);
    gp_Pln neutral(gp_Pnt(px, py, pz), gp_Dir(nx, ny, nz));
    for (int i = 0; i < count; ++i)
    {
      if (faces[i] < 1 || faces[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de cara fuera de rango");
      draft.Add(TopoDS::Face(map(faces[i])), gp_Dir(dx, dy, dz), angle, neutral);
      if (!draft.AddDone()) return fail(UO_OPERATION_FAILED, "la salida no se puede aplicar a una de las caras");
    }
    draft.Build();
    if (!draft.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo aplicar el ángulo de salida");
    History* h = nullptr;
    if (history)
    {
      h = record(draft, {&base});
      // DraftAngle no responde a Modified() por las caras que inclina: se pregunta a ModifiedShape (API 3; antes perdían el nombre).
      for (TopAbs_ShapeEnum type : {TopAbs_FACE, TopAbs_EDGE, TopAbs_VERTEX})
      {
        ShapeMap all = mapOf(base, type);
        for (int i = 1; i <= all.Extent(); ++i)
        {
          if (h->modified.IsBound(all(i)) || h->deleted.Contains(all(i))) continue;
          try
          {
            TopoDS_Shape m = draft.ModifiedShape(all(i));
            if (!m.IsNull() && !m.IsSame(all(i))) { ShapeList l; l.Append(m); h->modified.Bind(all(i), l); }
          }
          catch (const Standard_Failure&) {}
        }
      }
    }
    return emitWithHistory(draft.Shape(), result, h, history);
  });
}

UO_API int uo_mirror(int64_t shape, double px, double py, double pz, double nx, double ny, double nz, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!shape || !result || !coordinates({px, py, pz}) || !direction(nx, ny, nz)) return fail(UO_INVALID_ARGUMENT, "la simetría necesita un plano");
    gp_Trsf trsf;
    trsf.SetMirror(gp_Ax2(gp_Pnt(px, py, pz), gp_Dir(nx, ny, nz)));
    return emit(BRepBuilderAPI_Transform(*asShape(shape), trsf, true).Shape(), result);
  });
}

UO_API int uo_make_profile(const double* frame, const double* segments, int segment_count, const int* loop_sizes, const int* loop_parents, int loop_count, int64_t* result, int* seg_edges)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!frame || !segments || !loop_sizes || !loop_parents || !result || segment_count < 1 || loop_count < 1) return fail(UO_INVALID_ARGUMENT, "el perfil necesita tramos y lazos");
    for (int i = 0; i < 9; ++i)
      if (!coordinates({frame[i]})) return fail(UO_INVALID_ARGUMENT, "marco fuera de rango");
    if (!direction(frame[3], frame[4], frame[5]) || !direction(frame[6], frame[7], frame[8])) return fail(UO_INVALID_ARGUMENT, "marco sin ejes");
    gp_Ax3 axes(point(frame), gp_Dir(frame[6], frame[7], frame[8]), gp_Dir(frame[3], frame[4], frame[5]));
    gp_Pln plane(axes);
    std::vector<TopoDS_Edge> edges(segment_count);
    std::vector<TopoDS_Wire> wires(loop_count);
    int next = 0;
    for (int l = 0; l < loop_count; ++l)
    {
      if (loop_sizes[l] < 1 || next + loop_sizes[l] > segment_count) return fail(UO_INVALID_ARGUMENT, "lazos y tramos no casan");
      if (loop_parents[l] >= l || (loop_parents[l] >= 0 && loop_parents[loop_parents[l]] != -1)) return fail(UO_INVALID_ARGUMENT, "un agujero tiene que seguir a su lazo exterior");
      BRepBuilderAPI_MakeWire wire;
      for (int k = 0; k < loop_sizes[l]; ++k, ++next)
      {
        int status = segmentEdge(axes, segments + 7 * next, edges[next]);
        if (status != UO_OK) return status;
        wire.Add(edges[next]);
        if (wire.IsDone()) edges[next] = wire.Edge(); // MakeWire puede rehacer la arista al unir sus vértices
        if (!wire.IsDone()) return fail(UO_OPERATION_FAILED, "el contorno del perfil no está unido extremo con extremo");
      }
      if (!BRep_Tool::IsClosed(wire.Wire())) return fail(UO_OPERATION_FAILED, "el contorno del perfil no está cerrado");
      wires[l] = wire.Wire();
    }
    TopoDS_Compound compound;
    BRep_Builder builder;
    builder.MakeCompound(compound);
    int faceCount = 0;
    TopoDS_Shape single;
    for (int l = 0; l < loop_count; ++l)
    {
      if (loop_parents[l] != -1) continue;
      BRepBuilderAPI_MakeFace face(plane, wires[l], true);
      for (int h = 0; h < loop_count; ++h)
        if (loop_parents[h] == l) face.Add(TopoDS::Wire(wires[h].Reversed()));
      if (!face.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer la cara del perfil");
      ShapeFix_Face fix(face.Face());
      fix.FixOrientation();
      builder.Add(compound, fix.Face());
      single = fix.Face();
      ++faceCount;
    }
    TopoDS_Shape shape = faceCount == 1 ? single : TopoDS_Shape(compound);
    if (seg_edges)
    {
      ShapeMap map = mapOf(shape, TopAbs_EDGE);
      for (int i = 0; i < segment_count; ++i) seg_edges[i] = map.FindIndex(edges[i]);
    }
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(shape));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_compound(const int64_t* shapes, int count, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!shapes || count < 1 || !result) return fail(UO_INVALID_ARGUMENT, "el compuesto necesita formas");
    TopoDS_Compound compound;
    BRep_Builder builder;
    builder.MakeCompound(compound);
    for (int i = 0; i < count; ++i)
    {
      if (!shapes[i]) return fail(UO_INVALID_ARGUMENT, "asa nula");
      builder.Add(compound, *asShape(shapes[i]));
    }
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(compound));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_subshape(int64_t shape, int kind, int index, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind);
    if (!shape || !result || type == TopAbs_SHAPE) return fail(UO_INVALID_ARGUMENT, "asa o tipo no válido");
    ShapeMap map = mapOf(*asShape(shape), type);
    if (index < 1 || index > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(map(index)));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_face_info(int64_t shape, int index, double* v)
{
  return guarded([&] {
    if (!shape || !v) return fail(UO_INVALID_ARGUMENT, "asa nula");
    ShapeMap map = mapOf(*asShape(shape), TopAbs_FACE);
    if (index < 1 || index > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    const TopoDS_Face& face = TopoDS::Face(map(index));
    std::fill(v, v + 16, 0.0);
    GProp_GProps props;
    BRepGProp::SurfaceProperties(face, props);
    gp_Pnt c = props.CentreOfMass();
    BRepAdaptor_Surface surface(face);
    v[0] = surface.GetType();
    v[1] = props.Mass();
    v[2] = c.X();
    v[3] = c.Y();
    v[4] = c.Z();
    GeomAPI_ProjectPointOnSurf project(c, BRep_Tool::Surface(face));
    if (project.NbPoints() > 0)
    {
      double u, w;
      project.LowerDistanceParameters(u, w);
      gp_Pnt p;
      gp_Vec n;
      BRepGProp_Face(face).Normal(u, w, p, n);
      if (n.Magnitude() > 1e-12)
      {
        n.Normalize();
        v[5] = n.X();
        v[6] = n.Y();
        v[7] = n.Z();
      }
    }
    auto axis = [&](const gp_Ax1& a) {
      v[8] = a.Location().X();
      v[9] = a.Location().Y();
      v[10] = a.Location().Z();
      v[11] = a.Direction().X();
      v[12] = a.Direction().Y();
      v[13] = a.Direction().Z();
    };
    switch (surface.GetType())
    {
      case GeomAbs_Plane:
      {
        gp_Ax1 normal = surface.Plane().Axis();
        if (face.Orientation() == TopAbs_REVERSED) normal.Reverse();
        axis(normal);
        break;
      }
      case GeomAbs_Cylinder: axis(surface.Cylinder().Axis()); v[14] = surface.Cylinder().Radius(); break;
      case GeomAbs_Cone: axis(surface.Cone().Axis()); v[14] = surface.Cone().SemiAngle(); break;
      case GeomAbs_Sphere:
      {
        gp_Pnt o = surface.Sphere().Location();
        v[8] = o.X();
        v[9] = o.Y();
        v[10] = o.Z();
        v[14] = surface.Sphere().Radius();
        break;
      }
      case GeomAbs_Torus: axis(surface.Torus().Axis()); v[14] = surface.Torus().MajorRadius(); break;
      default: break;
    }
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_edge_info(int64_t shape, int index, double* v)
{
  return guarded([&] {
    if (!shape || !v) return fail(UO_INVALID_ARGUMENT, "asa nula");
    ShapeMap map = mapOf(*asShape(shape), TopAbs_EDGE);
    if (index < 1 || index > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    const TopoDS_Edge& edge = TopoDS::Edge(map(index));
    std::fill(v, v + 20, 0.0);
    if (BRep_Tool::Degenerated(edge))
    {
      v[0] = 8;
      v[19] = 1;
      return static_cast<int>(UO_OK);
    }
    BRepAdaptor_Curve curve(edge);
    GProp_GProps props;
    BRepGProp::LinearProperties(edge, props);
    double t0 = curve.FirstParameter(), t1 = curve.LastParameter();
    gp_Pnt m = curve.Value((t0 + t1) / 2), a = curve.Value(t0), b = curve.Value(t1);
    if (edge.Orientation() == TopAbs_REVERSED) std::swap(a, b);
    v[0] = curve.GetType();
    v[1] = props.Mass();
    v[2] = m.X();
    v[3] = m.Y();
    v[4] = m.Z();
    v[5] = a.X();
    v[6] = a.Y();
    v[7] = a.Z();
    v[8] = b.X();
    v[9] = b.Y();
    v[10] = b.Z();
    if (curve.GetType() == GeomAbs_Line)
    {
      gp_Dir d = curve.Line().Direction();
      v[14] = d.X();
      v[15] = d.Y();
      v[16] = d.Z();
    }
    else if (curve.GetType() == GeomAbs_Circle)
    {
      gp_Circ c = curve.Circle();
      v[11] = c.Location().X();
      v[12] = c.Location().Y();
      v[13] = c.Location().Z();
      v[14] = c.Axis().Direction().X();
      v[15] = c.Axis().Direction().Y();
      v[16] = c.Axis().Direction().Z();
      v[17] = c.Radius();
    }
    v[18] = BRep_Tool::IsClosed(edge) || a.Distance(b) < 1e-7 ? 1 : 0;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_adjacent(int64_t shape, int kind, int index, int other_kind, int* out, int capacity, int* count)
{
  return guarded([&] {
    TopAbs_ShapeEnum type = toTopAbs(kind), other = toTopAbs(other_kind);
    if (!shape || !count || (capacity > 0 && !out) || type == TopAbs_SHAPE || other == TopAbs_SHAPE || type == other) return fail(UO_INVALID_ARGUMENT, "argumentos de la adyacencia");
    const TopoDS_Shape& s = *asShape(shape);
    ShapeMap map = mapOf(s, type);
    if (index < 1 || index > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice fuera de rango");
    ShapeMap others = mapOf(s, other);
    ShapeList found;
    if (other > type)
    {
      for (TopExp_Explorer e(map(index), other); e.More(); e.Next()) found.Append(e.Current());
    }
    else
    {
      NCollection_IndexedDataMap<TopoDS_Shape, ShapeList, TopTools_ShapeMapHasher> ancestors;
      TopExp::MapShapesAndAncestors(s, type, other, ancestors);
      found = ancestors.FindFromKey(map(index));
    }
    writeIndices(others, found, out, capacity, count);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_classify(int64_t shape, double x, double y, double z, int* state)
{
  return guarded([&] {
    if (!shape || !state || !coordinates({x, y, z})) return fail(UO_INVALID_ARGUMENT, "asa o punto no válido");
    BRepClass3d_SolidClassifier classifier(*asShape(shape), gp_Pnt(x, y, z), 1e-6);
    TopAbs_State s = classifier.State();
    *state = s == TopAbs_IN ? 0 : s == TopAbs_ON ? 2 : 1;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_ray(int64_t shape, double ox, double oy, double oz, double dx, double dy, double dz, int* faces, double* params, int capacity, int* count)
{
  return guarded([&] {
    if (!shape || !count || (capacity > 0 && (!faces || !params)) || !coordinates({ox, oy, oz}) || !direction(dx, dy, dz)) return fail(UO_INVALID_ARGUMENT, "rayo no válido");
    const TopoDS_Shape& s = *asShape(shape);
    IntCurvesFace_ShapeIntersector intersector;
    intersector.Load(s, 1e-7);
    intersector.Perform(gp_Lin(gp_Pnt(ox, oy, oz), gp_Dir(dx, dy, dz)), -1e-9, Limit);
    ShapeMap map = mapOf(s, TopAbs_FACE);
    std::vector<std::pair<double, int>> hits;
    for (int i = 1; i <= intersector.NbPnt(); ++i) hits.emplace_back(intersector.WParameter(i), map.FindIndex(intersector.Face(i)));
    std::sort(hits.begin(), hits.end());
    *count = static_cast<int>(hits.size());
    for (int i = 0; i < std::min(capacity, *count); ++i)
    {
      params[i] = hits[i].first;
      faces[i] = hits[i].second;
    }
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_halfspace_face(int64_t shape, int face, double rx, double ry, double rz, double extent, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!shape || !result || !coordinates({rx, ry, rz}) || !positive(extent)) return fail(UO_INVALID_ARGUMENT, "semiespacio no válido");
    ShapeMap map = mapOf(*asShape(shape), TopAbs_FACE);
    if (face < 1 || face > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de cara fuera de rango");
    const TopoDS_Face& f = TopoDS::Face(map(face));
    occ::handle<Geom_Surface> surface = BRep_Tool::Surface(f);
    double u1, u2, v1, v2, nu1, nu2, nv1, nv2;
    BRepTools::UVBounds(f, u1, u2, v1, v2);
    surface->Bounds(nu1, nu2, nv1, nv2);
    // La superficie se extiende hasta sus límites naturales o, si no los tiene, `extent` más allá de la cara.
    auto widen = [&](double lo, double hi, double natLo, double natHi, bool periodic, double period, double& a, double& b) {
      if (periodic)
      {
        a = natLo;
        b = natLo + period;
        return;
      }
      a = Precision::IsInfinite(natLo) ? lo - extent : natLo;
      b = Precision::IsInfinite(natHi) ? hi + extent : natHi;
    };
    double a1, a2, b1, b2;
    widen(u1, u2, nu1, nu2, surface->IsUPeriodic(), surface->IsUPeriodic() ? surface->UPeriod() : 0, a1, a2);
    widen(v1, v2, nv1, nv2, surface->IsVPeriodic(), surface->IsVPeriodic() ? surface->VPeriod() : 0, b1, b2);
    BRepBuilderAPI_MakeFace big(surface, a1, a2, b1, b2, 1e-7);
    if (!big.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo extender la cara");
    BRepPrimAPI_MakeHalfSpace half(big.Face(), gp_Pnt(rx, ry, rz));
    if (!half.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer el semiespacio");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(half.Solid()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_halfspace_plane(double px, double py, double pz, double nx, double ny, double nz, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!result || !coordinates({px, py, pz}) || !direction(nx, ny, nz)) return fail(UO_INVALID_ARGUMENT, "plano no válido");
    gp_Dir n(nx, ny, nz);
    BRepBuilderAPI_MakeFace face(gp_Pln(gp_Pnt(px, py, pz), n));
    BRepPrimAPI_MakeHalfSpace half(face.Face(), gp_Pnt(px - n.X(), py - n.Y(), pz - n.Z()));
    if (!half.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer el semiespacio");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(half.Solid()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_section(int64_t shape, double px, double py, double pz, double nx, double ny, double nz, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!shape || !result || !coordinates({px, py, pz}) || !direction(nx, ny, nz)) return fail(UO_INVALID_ARGUMENT, "plano de sección no válido");
    const TopoDS_Shape& s = *asShape(shape);
    Bnd_Box box;
    BRepBndLib::Add(s, box);
    if (box.IsVoid()) return fail(UO_INVALID_ARGUMENT, "forma vacía");
    double size = std::sqrt(box.SquareExtent()) + gp_Pnt(px, py, pz).Distance(box.CornerMin()) + 1;
    BRepBuilderAPI_MakeFace face(gp_Pln(gp_Pnt(px, py, pz), gp_Dir(nx, ny, nz)), -size, size, -size, size);
    // El común de un sólido con una cara es la parte de la cara que queda dentro: la sección exacta, con sus agujeros.
    BRepAlgoAPI_Common common(s, face.Face());
    if (common.HasErrors()) return fail(UO_OPERATION_FAILED, "no se pudo cortar la forma");
    if (mapOf(common.Shape(), TopAbs_FACE).Extent() == 0) return fail(UO_INVALID_RESULT, "el plano no corta la pieza");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(common.Shape()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_surface_properties(int64_t shape, double* v)
{
  return guarded([&] {
    if (!shape || !v) return fail(UO_INVALID_ARGUMENT, "asa nula");
    GProp_GProps props;
    BRepGProp::SurfaceProperties(*asShape(shape), props);
    gp_Pnt c = props.CentreOfMass();
    gp_Mat m = props.MatrixOfInertia();
    double values[10] = {props.Mass(), c.X(), c.Y(), c.Z(), m(1, 1), m(2, 2), m(3, 3), m(1, 2), m(1, 3), m(2, 3)};
    std::memcpy(v, values, sizeof(values));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_distance(int64_t a, int kind_a, int index_a, int64_t b, int kind_b, int index_b, double* v)
{
  return guarded([&] {
    if (!a || !b || !v) return fail(UO_INVALID_ARGUMENT, "asa nula");
    auto pick = [&](int64_t h, int kind, int index, TopoDS_Shape& out) {
      if (index == 0)
      {
        out = *asShape(h);
        return true;
      }
      TopAbs_ShapeEnum type = toTopAbs(kind);
      if (type == TopAbs_SHAPE) return false;
      ShapeMap map = mapOf(*asShape(h), type);
      if (index < 1 || index > map.Extent()) return false;
      out = map(index);
      return true;
    };
    TopoDS_Shape sa, sb;
    if (!pick(a, kind_a, index_a, sa) || !pick(b, kind_b, index_b, sb)) return fail(UO_INVALID_ARGUMENT, "subforma fuera de rango");
    BRepExtrema_DistShapeShape dist(sa, sb);
    if (!dist.IsDone() || dist.NbSolution() < 1) return fail(UO_OPERATION_FAILED, "no se pudo medir la distancia");
    gp_Pnt p = dist.PointOnShape1(1), q = dist.PointOnShape2(1);
    double values[7] = {dist.Value(), p.X(), p.Y(), p.Z(), q.X(), q.Y(), q.Z()};
    std::memcpy(v, values, sizeof(values));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_brep_save(int64_t shape, int64_t* blob, int* size)
{
  if (blob) *blob = 0;
  return guarded([&] {
    if (!shape || !blob || !size) return fail(UO_INVALID_ARGUMENT, "asa nula");
    std::ostringstream stream;
    BRepTools::Write(*asShape(shape), stream, false, false, TopTools_FormatVersion_CURRENT);
    auto text = new std::string(stream.str());
    *size = static_cast<int>(text->size());
    *blob = reinterpret_cast<int64_t>(text);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_blob_read(int64_t blob, unsigned char* buffer)
{
  return guarded([&] {
    auto text = reinterpret_cast<std::string*>(blob);
    if (!text || !buffer) return fail(UO_INVALID_ARGUMENT, "asa nula");
    std::memcpy(buffer, text->data(), text->size());
    return static_cast<int>(UO_OK);
  });
}

UO_API void uo_blob_free(int64_t blob)
{
  delete reinterpret_cast<std::string*>(blob);
}

UO_API int uo_brep_load(const unsigned char* data, int size, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!data || size < 1 || !result) return fail(UO_INVALID_ARGUMENT, "datos vacíos");
    std::istringstream stream(std::string(reinterpret_cast<const char*>(data), static_cast<size_t>(size)));
    TopoDS_Shape shape;
    BRep_Builder builder;
    BRepTools::Read(shape, stream, builder);
    if (shape.IsNull()) return fail(UO_INVALID_RESULT, "la caché no trae una forma");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(shape));
    return static_cast<int>(UO_OK);
  });
}

} // extern "C"

// ---- API 3: operaciones avanzadas (ronda C3) ----
namespace
{
// La cara de perfil o el lazo dados como alambre de sección (de una cara, su lazo exterior).
bool sectionWire(const TopoDS_Shape& shape, TopoDS_Wire& wire)
{
  if (shape.ShapeType() == TopAbs_FACE) wire = BRepTools::OuterWire(TopoDS::Face(shape));
  else if (shape.ShapeType() == TopAbs_WIRE) wire = TopoDS::Wire(shape);
  else return false;
  return !wire.IsNull();
}

gp_Pnt centroid(const TopoDS_Shape& face)
{
  GProp_GProps props;
  BRepGProp::SurfaceProperties(face, props);
  return props.CentreOfMass();
}

// La trayectoria empezando donde está el perfil, porque MakePipeShell barre desde el principio del alambre sin mover el perfil.
// Abierta: por el extremo más cercano a él (si no, se le da la vuelta), y ese extremo tiene que estar en el plano del perfil.
// Cerrada: por el punto de la trayectoria más cercano al centro del perfil, partiendo ahí la arista si hace falta.
int startSpine(TopoDS_Wire& spine, const gp_Pnt& target, const occ::handle<Geom_Plane>& plane)
{
  const double tol = 1e-3;
  std::vector<TopoDS_Edge> edges;
  for (BRepTools_WireExplorer x(spine); x.More(); x.Next()) edges.push_back(x.Current());
  if (edges.empty()) return fail(UO_INVALID_ARGUMENT, "la trayectoria no tiene aristas");
  auto head = [](const TopoDS_Edge& e) { return BRep_Tool::Pnt(TopExp::FirstVertex(e, true)); };
  auto tail = [](const TopoDS_Edge& e) { return BRep_Tool::Pnt(TopExp::LastVertex(e, true)); };
  auto rebuild = [&](const std::vector<TopoDS_Edge>& order) {
    BRepBuilderAPI_MakeWire wire;
    for (const TopoDS_Edge& e : order) wire.Add(e);
    if (!wire.IsDone()) return false;
    spine = wire.Wire();
    return true;
  };
  auto onPlane = [&](const gp_Pnt& p) { return plane.IsNull() || plane->Pln().Distance(p) <= tol; };
  auto rotate = [&](size_t from) {
    if (from == 0) return static_cast<int>(UO_OK);
    std::vector<TopoDS_Edge> order;
    for (size_t i = 0; i < edges.size(); ++i) order.push_back(edges[(from + i) % edges.size()]);
    return rebuild(order) ? static_cast<int>(UO_OK) : fail(UO_OPERATION_FAILED, "no se pudo reordenar la trayectoria");
  };
  if (head(edges.front()).Distance(tail(edges.back())) > 1e-6)
  {
    if (target.Distance(tail(edges.back())) < target.Distance(head(edges.front())))
    {
      std::vector<TopoDS_Edge> order;
      for (auto it = edges.rbegin(); it != edges.rend(); ++it) order.push_back(TopoDS::Edge(it->Reversed()));
      if (!rebuild(order)) return fail(UO_OPERATION_FAILED, "no se pudo dar la vuelta a la trayectoria");
      edges = order;
    }
    if (!onPlane(head(edges.front()))) return fail(UO_INVALID_ARGUMENT, "el perfil tiene que estar en el principio de la trayectoria");
    return UO_OK;
  }

  BRepExtrema_DistShapeShape closest(BRepBuilderAPI_MakeVertex(target).Vertex(), spine);
  if (!closest.IsDone() || closest.NbSolution() < 1) return fail(UO_OPERATION_FAILED, "no se pudo situar el perfil en la trayectoria");
  gp_Pnt at = closest.PointOnShape2(1);
  if (!onPlane(at)) return fail(UO_INVALID_ARGUMENT, "el perfil tiene que estar sobre la trayectoria cerrada");
  size_t k = edges.size();
  double t = 0;
  if (closest.SupportTypeShape2(1) == BRepExtrema_IsOnEdge)
  {
    const TopoDS_Shape& support = closest.SupportOnShape2(1);
    for (k = 0; k < edges.size(); ++k)
      if (edges[k].IsSame(support)) break;
    closest.ParOnEdgeS2(1, t);
  }
  if (k == edges.size())
  {
    // En un vértice: se empieza por la arista que sale de él.
    size_t best = 0;
    for (size_t i = 1; i < edges.size(); ++i)
      if (at.Distance(head(edges[i])) < at.Distance(head(edges[best]))) best = i;
    return rotate(best);
  }
  const TopoDS_Edge e = edges[k];
  if (at.Distance(head(e)) <= tol) return rotate(k);
  if (at.Distance(tail(e)) <= tol) return rotate((k + 1) % edges.size());
  double f, l;
  occ::handle<Geom_Curve> curve = BRep_Tool::Curve(e, f, l);
  if (curve.IsNull()) return fail(UO_OPERATION_FAILED, "una arista de la trayectoria no tiene curva");
  TopoDS_Edge plain = TopoDS::Edge(e.Oriented(TopAbs_FORWARD));
  TopoDS_Vertex vf = TopExp::FirstVertex(plain), vl = TopExp::LastVertex(plain);
  TopoDS_Vertex v = BRepBuilderAPI_MakeVertex(curve->Value(t)).Vertex();
  TopoDS_Edge a = BRepBuilderAPI_MakeEdge(curve, vf, v, f, t).Edge(), b = BRepBuilderAPI_MakeEdge(curve, v, vl, t, l).Edge();
  bool forward = e.Orientation() != TopAbs_REVERSED;
  // Hacia delante se recorre a y luego b; al revés, b y luego a, invertidas. Se empieza en v.
  TopoDS_Edge first = forward ? b : TopoDS::Edge(a.Reversed()), last = forward ? a : TopoDS::Edge(b.Reversed());
  std::vector<TopoDS_Edge> order{first};
  for (size_t i = 1; i < edges.size(); ++i) order.push_back(edges[(k + i) % edges.size()]);
  order.push_back(last);
  return rebuild(order) ? static_cast<int>(UO_OK) : fail(UO_OPERATION_FAILED, "no se pudo partir la trayectoria cerrada en el perfil");
}

// Ley de escala de una guía en el borde: distancia de cada punto de la trayectoria al de la guía en la misma fracción del largo,
// dividida por la del principio. Parámetro de la ley en [0, 1], como Law_Linear del final escalado.
int guideLaw(const TopoDS_Wire& spine, const TopoDS_Wire& guide, occ::handle<Law_Function>& law)
{
  auto sample = [](const TopoDS_Wire& w, int n, std::vector<gp_Pnt>& p, std::vector<double>& s) {
    BRepAdaptor_CompCurve c(w);
    p.resize(n + 1);
    s.assign(n + 1, 0);
    for (int i = 0; i <= n; ++i)
    {
      p[i] = c.Value(c.FirstParameter() + (c.LastParameter() - c.FirstParameter()) * i / n);
      if (i > 0) s[i] = s[i - 1] + p[i - 1].Distance(p[i]);
    }
  };
  std::vector<gp_Pnt> sp, gq;
  std::vector<double> ss, gs;
  const int n = 64, m = 1024;
  sample(spine, n, sp, ss);
  sample(guide, m, gq, gs);
  if (ss[n] < 1e-9 || gs[m] < 1e-9) return fail(UO_INVALID_ARGUMENT, "la trayectoria o la guía no tienen largo");
  auto onGuide = [&](double fraction) {
    double target = fraction * gs[m];
    int j = static_cast<int>(std::lower_bound(gs.begin(), gs.end(), target) - gs.begin());
    if (j <= 0) return gq[0];
    if (j > m) return gq[m];
    double t = (target - gs[j - 1]) / std::max(1e-12, gs[j] - gs[j - 1]);
    return gp_Pnt(gq[j - 1].XYZ() * (1 - t) + gq[j].XYZ() * t);
  };
  NCollection_Array1<gp_Pnt2d> values(1, n + 1);
  double d0 = sp[0].Distance(onGuide(0));
  if (d0 < 1e-6) return fail(UO_INVALID_ARGUMENT, "la guía empieza sobre la trayectoria");
  for (int i = 0; i <= n; ++i)
  {
    double d = sp[i].Distance(onGuide(ss[i] / ss[n]));
    if (d < 1e-6) return fail(UO_INVALID_ARGUMENT, "la guía toca la trayectoria");
    values(i + 1) = gp_Pnt2d(ss[i] / ss[n], d / d0);
  }
  occ::handle<Law_Interpol> interpol = new Law_Interpol();
  interpol->Set(values, false);
  law = interpol;
  return UO_OK;
}

// Espina auxiliar de una torsión: un punto cerca de la trayectoria que gira `twist` radianes respecto a un marco sin giro
// propio (doble reflexión de Wang), en proporción al largo recorrido y en el plano normal de cada punto.
int twistSpine(const TopoDS_Wire& spine, double twist, TopoDS_Wire& aux)
{
  BRepAdaptor_CompCurve curve(spine);
  double a = curve.FirstParameter(), b = curve.LastParameter();
  int edges = 0;
  for (TopExp_Explorer x(spine, TopAbs_EDGE); x.More(); x.Next()) ++edges;
  int n = std::max(64, 32 * edges) + static_cast<int>(std::abs(twist) / (3.14159265358979323846 / 16));
  std::vector<gp_Pnt> p(n + 1);
  std::vector<gp_Vec> tan(n + 1);
  for (int i = 0; i <= n; ++i)
  {
    curve.D1(a + (b - a) * i / n, p[i], tan[i]);
    if (tan[i].Magnitude() < 1e-12) return fail(UO_OPERATION_FAILED, "la trayectoria tiene un tramo sin dirección");
    tan[i].Normalize();
  }
  gp_Vec any = std::abs(tan[0].X()) < 0.9 ? gp_Vec(1, 0, 0) : gp_Vec(0, 1, 0);
  gp_Vec r = (any - tan[0] * any.Dot(tan[0])).Normalized();
  std::vector<double> s(n + 1, 0);
  for (int i = 1; i <= n; ++i) s[i] = s[i - 1] + p[i - 1].Distance(p[i]);
  double radius = std::min(1.0, s[n] / 10);
  NCollection_Array1<gp_Pnt> points(1, n + 1);
  for (int i = 0; i <= n; ++i)
  {
    if (i > 0)
    {
      gp_Vec v1(p[i - 1], p[i]);
      double c1 = v1.Dot(v1);
      if (c1 > 1e-24)
      {
        gp_Vec rl = r - v1 * (2 / c1 * v1.Dot(r)), tl = tan[i - 1] - v1 * (2 / c1 * v1.Dot(tan[i - 1]));
        gp_Vec v2 = tan[i] - tl;
        double c2 = v2.Dot(v2);
        r = c2 > 1e-24 ? rl - v2 * (2 / c2 * v2.Dot(rl)) : rl;
      }
      r = (r - tan[i] * r.Dot(tan[i])).Normalized();
    }
    double angle = twist * s[i] / s[n];
    gp_Vec q = r * std::cos(angle) + tan[i].Crossed(r) * std::sin(angle);
    points(i + 1) = p[i].Translated(q * radius);
  }
  GeomAPI_PointsToBSpline fit(points, 3, 8, GeomAbs_C2, 1e-6);
  if (!fit.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo calcular la torsión");
  occ::handle<Geom_Curve> fitted = fit.Curve();
  aux = BRepBuilderAPI_MakeWire(BRepBuilderAPI_MakeEdge(fitted).Edge()).Wire();
  return UO_OK;
}
} // namespace

extern "C" {

UO_API int uo_make_path(const double* frame, const double* segments, int segment_count, int64_t* result, int* seg_edges)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!frame || !segments || !result || segment_count < 1) return fail(UO_INVALID_ARGUMENT, "la trayectoria necesita tramos");
    for (int i = 0; i < 9; ++i)
      if (!coordinates({frame[i]})) return fail(UO_INVALID_ARGUMENT, "marco fuera de rango");
    if (!direction(frame[3], frame[4], frame[5]) || !direction(frame[6], frame[7], frame[8])) return fail(UO_INVALID_ARGUMENT, "marco sin ejes");
    gp_Ax3 axes(point(frame), gp_Dir(frame[6], frame[7], frame[8]), gp_Dir(frame[3], frame[4], frame[5]));
    std::vector<TopoDS_Edge> edges(segment_count);
    BRepBuilderAPI_MakeWire wire;
    for (int k = 0; k < segment_count; ++k)
    {
      int status = segmentEdge(axes, segments + 7 * k, edges[k]);
      if (status != UO_OK) return status;
      wire.Add(edges[k]);
      if (!wire.IsDone()) return fail(UO_OPERATION_FAILED, "la trayectoria no está unida extremo con extremo");
      edges[k] = wire.Edge();
    }
    TopoDS_Wire w = wire.Wire();
    if (seg_edges)
    {
      ShapeMap map = mapOf(w, TopAbs_EDGE);
      for (int i = 0; i < segment_count; ++i) seg_edges[i] = map.FindIndex(edges[i]);
    }
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(w));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_make_wire(int64_t edges, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!edges || !result) return fail(UO_INVALID_ARGUMENT, "el alambre necesita aristas");
    ShapeList list;
    for (TopExp_Explorer e(*asShape(edges), TopAbs_EDGE); e.More(); e.Next()) list.Append(e.Current());
    if (list.IsEmpty()) return fail(UO_INVALID_ARGUMENT, "no hay aristas");
    BRepBuilderAPI_MakeWire wire;
    wire.Add(list);
    if (!wire.IsDone()) return fail(UO_OPERATION_FAILED, "las aristas no forman una cadena continua");
    if (mapOf(wire.Wire(), TopAbs_EDGE).Extent() != mapOf(*asShape(edges), TopAbs_EDGE).Extent()) return fail(UO_OPERATION_FAILED, "las aristas no forman una sola cadena");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(wire.Wire()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_make_vertex(double x, double y, double z, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!result || !coordinates({x, y, z})) return fail(UO_INVALID_ARGUMENT, "punto fuera de rango");
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(BRepBuilderAPI_MakeVertex(gp_Pnt(x, y, z)).Vertex()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_make_helix(double px, double py, double pz, double ax, double ay, double az, double sx, double sy, double sz, double pitch, double height, double taper, int left, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!result || !coordinates({px, py, pz, sx, sy, sz}) || !direction(ax, ay, az) || !positive(pitch) || !positive(height) || !(taper > -1.4 && taper < 1.4))
      return fail(UO_INVALID_ARGUMENT, "la hélice necesita eje, paso y alto positivos y una conicidad menor de 80°");
    double turns = height / pitch;
    if (turns > 2000) return fail(UO_INVALID_ARGUMENT, "la hélice tiene más de 2000 vueltas");
    gp_Dir axis(ax, ay, az);
    gp_Pnt start(sx, sy, sz), base(px, py, pz);
    gp_Pnt foot = base.Translated(gp_Vec(axis) * gp_Vec(base, start).Dot(gp_Vec(axis)));
    gp_Vec radial(foot, start);
    double r = radial.Magnitude();
    if (r < 1e-6) return fail(UO_INVALID_ARGUMENT, "el punto de partida de la hélice está sobre su eje");
    gp_Ax3 frame(foot, axis, gp_Dir(radial));
    occ::handle<Geom_Surface> surface;
    double rise = pitch;
    if (std::abs(taper) < 1e-12) surface = new Geom_CylindricalSurface(frame, r);
    else
    {
      surface = new Geom_ConicalSurface(frame, taper, r);
      rise = pitch / std::cos(taper); // v va por la generatriz
    }
    const double turn = 2 * 3.14159265358979323846;
    gp_Dir2d along(left ? -turn : turn, rise);
    double perTurn = std::sqrt(turn * turn + rise * rise);
    occ::handle<Geom2d_Line> line = new Geom2d_Line(gp_Pnt2d(0, 0), along);
    // Una arista por vuelta: la aproximación 3D de una hélice larga en una sola B-spline pierde precisión.
    BRepBuilderAPI_MakeWire wire;
    int whole = static_cast<int>(std::ceil(turns - 1e-9));
    for (int k = 0; k < whole; ++k)
    {
      double t0 = k * perTurn, t1 = std::min(turns, k + 1.0) * perTurn;
      TopoDS_Edge edge = BRepBuilderAPI_MakeEdge(line, surface, t0, t1).Edge();
      BRepLib::BuildCurves3d(edge, 1e-6, GeomAbs_C2, 14, 200);
      wire.Add(edge);
      if (!wire.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo unir la hélice");
    }
    *result = reinterpret_cast<int64_t>(new TopoDS_Shape(wire.Wire()));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_sweep(int64_t profile, int64_t path, int mode, double bx, double by, double bz, int transition, double end_scale, int64_t guide, int contact, double twist, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!profile || !path || !result || mode < 0 || mode > 2 || transition < 0 || transition > 2 || contact < 0 || contact > 1 || !positive(end_scale) || !coordinates({twist}))
      return fail(UO_INVALID_ARGUMENT, "argumentos del barrido");
    if (mode == 1 && !direction(bx, by, bz)) return fail(UO_INVALID_ARGUMENT, "el barrido con binormal fija necesita una dirección");
    if (guide && std::abs(twist) > 1e-12) return fail(UO_INVALID_ARGUMENT, "el barrido lleva torsión o curva guía, no las dos");
    if (contact == 1 && (!guide || std::abs(end_scale - 1) > 1e-12)) return fail(UO_INVALID_ARGUMENT, "con la guía en el borde, la escala la da la guía");
    TopoDS_Wire section;
    const TopoDS_Shape& p = *asShape(profile);
    if (!sectionWire(p, section)) return fail(UO_INVALID_ARGUMENT, "el perfil del barrido tiene que ser una cara o un lazo");
    const TopoDS_Shape& spineShape = *asShape(path);
    TopoDS_Wire spine;
    if (spineShape.ShapeType() == TopAbs_WIRE) spine = TopoDS::Wire(spineShape);
    else if (spineShape.ShapeType() == TopAbs_EDGE) spine = BRepBuilderAPI_MakeWire(TopoDS::Edge(spineShape)).Wire();
    else return fail(UO_INVALID_ARGUMENT, "la trayectoria tiene que ser un alambre");
    {
      gp_Pnt target;
      if (p.ShapeType() == TopAbs_FACE) target = centroid(p);
      else
      {
        GProp_GProps props;
        BRepGProp::LinearProperties(section, props);
        target = props.CentreOfMass();
      }
      BRepLib_FindSurface find(section, 1e-6, true);
      occ::handle<Geom_Plane> plane = find.Found() ? occ::down_cast<Geom_Plane>(find.Surface()) : occ::handle<Geom_Plane>();
      int status = startSpine(spine, target, plane);
      if (status != UO_OK) return status;
    }
    TopoDS_Wire aux;
    if (guide)
    {
      const TopoDS_Shape& g = *asShape(guide);
      if (g.ShapeType() == TopAbs_WIRE) aux = TopoDS::Wire(g);
      else if (g.ShapeType() == TopAbs_EDGE) aux = BRepBuilderAPI_MakeWire(TopoDS::Edge(g)).Wire();
      else return fail(UO_INVALID_ARGUMENT, "la curva guía tiene que ser un alambre");
    }
    else if (std::abs(twist) > 1e-12)
    {
      int status = twistSpine(spine, twist, aux);
      if (status != UO_OK) return status;
    }
    BRepOffsetAPI_MakePipeShell pipe(spine);
    // El punto de la guía es el que corta el plano normal de la trayectoria (la torsión propia ya va en él): por proporción de
    // largo (CurvilinearEquivalence) OCCT aproxima la superficie y pierde un 1 % de volumen en un prisma torcido. En el borde la
    // guía solo escala: orientar además por ella deforma el perfil.
    if (!aux.IsNull() && contact == 0) pipe.SetMode(aux, false, BRepFill_NoContact);
    else if (mode == 0) pipe.SetMode(false);
    else if (mode == 1) pipe.SetMode(gp_Dir(bx, by, bz));
    else pipe.SetMode(true);
    pipe.SetTransitionMode(transition == 1 ? BRepBuilderAPI_RoundCorner : transition == 2 ? BRepBuilderAPI_RightCorner : BRepBuilderAPI_Transformed);
    if (contact == 1)
    {
      // Guía en el borde: el perfil se escala (alrededor de la trayectoria) con la distancia a la guía. ContactOnBorder de OCCT
      // supone un perfil que va de la trayectoria a la guía y deforma uno centrado; esta ley es la de SolidWorks.
      occ::handle<Law_Function> law;
      int status = guideLaw(spine, aux, law);
      if (status != UO_OK) return status;
      pipe.SetLaw(section, law, false, false);
    }
    else if (std::abs(end_scale - 1) > 1e-12)
    {
      occ::handle<Law_Linear> law = new Law_Linear();
      law->Set(0, 1, 1, end_scale);
      pipe.SetLaw(section, law, false, false);
    }
    else pipe.Add(section, false, false);
    pipe.Build();
    if (!pipe.IsDone()) return fail(UO_OPERATION_FAILED, "el perfil no se puede llevar por esa trayectoria");
    if (!pipe.MakeSolid()) return fail(UO_OPERATION_FAILED, "el barrido no cierra un sólido");
    TopoDS_Shape shape = pipe.Shape();
    History* h = nullptr;
    if (history)
    {
      h = record(pipe, {&section});
      // Tapas: las caras con las que MakeSolid cierra el principio y el final (en una trayectoria cerrada no hay). Antes se
      // decidía por cercanía y una esquina redonda podía pasar por tapa.
      ShapeMap faces = mapOf(shape, TopAbs_FACE);
      TopoDS_Shape first = pipe.FirstShape(), last = pipe.LastShape();
      if (!first.IsNull() && first.ShapeType() == TopAbs_FACE && faces.Contains(first)) h->first.Append(first);
      if (!last.IsNull() && last.ShapeType() == TopAbs_FACE && faces.Contains(last)) h->last.Append(last);
    }
    return emitWithHistory(shape, result, h, history);
  });
}

UO_API int uo_loft(const int64_t* sections, int count, int ruled, int64_t* result, int64_t* history)
{
  if (result) *result = 0;
  if (history) *history = 0;
  return guarded([&] {
    if (!sections || count < 2 || !result) return fail(UO_INVALID_ARGUMENT, "el recubrimiento necesita al menos dos secciones");
    BRepOffsetAPI_ThruSections loft(true, ruled != 0, 1e-6);
    loft.SetMutableInput(false); // el historial va por las aristas de las secciones tal como llegan
    std::vector<TopoDS_Shape> used;
    for (int i = 0; i < count; ++i)
    {
      if (!sections[i]) return fail(UO_INVALID_ARGUMENT, "asa nula");
      const TopoDS_Shape& s = *asShape(sections[i]);
      if (s.ShapeType() == TopAbs_VERTEX)
      {
        if (i != 0 && i != count - 1) return fail(UO_INVALID_ARGUMENT, "un punto solo puede ser la primera o la última sección");
        loft.AddVertex(TopoDS::Vertex(s));
        used.push_back(s);
        continue;
      }
      TopoDS_Wire wire;
      if (!sectionWire(s, wire)) return fail(UO_INVALID_ARGUMENT, "cada sección tiene que ser una cara, un lazo o un punto");
      loft.AddWire(wire);
      used.push_back(wire);
    }
    loft.CheckCompatibility(true);
    loft.Build();
    if (!loft.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer el recubrimiento por esas secciones");
    History* h = nullptr;
    if (history)
    {
      std::vector<const TopoDS_Shape*> args;
      for (const TopoDS_Shape& s : used) args.push_back(&s);
      h = recordAll(loft, args);
      if (!loft.FirstShape().IsNull()) h->first.Append(loft.FirstShape());
      if (!loft.LastShape().IsNull()) h->last.Append(loft.LastShape());
    }
    return emitWithHistory(loft.Shape(), result, h, history);
  });
}

} // extern "C"

namespace
{
// Las aristas de un compuesto de HLRBRep_HLRToShape (ya en el plano del papel, z = 0) como tramos [visible, tipo, n, ...].
void hlrEdges(const TopoDS_Shape& compound, bool visible, double deflection, std::vector<double>& out)
{
  if (compound.IsNull()) return;
  BRepLib::BuildCurves3d(compound);
  for (TopExp_Explorer it(compound, TopAbs_EDGE); it.More(); it.Next())
  {
    const TopoDS_Edge& edge = TopoDS::Edge(it.Current());
    if (BRep_Tool::Degenerated(edge)) continue;
    BRepAdaptor_Curve curve(edge);
    double u0 = curve.FirstParameter(), u1 = curve.LastParameter();
    if (!(u1 > u0)) continue;
    if (curve.GetType() == GeomAbs_Line)
    {
      gp_Pnt a = curve.Value(u0), b = curve.Value(u1);
      out.insert(out.end(), {visible ? 1.0 : 0.0, 0.0, 4.0, a.X(), a.Y(), b.X(), b.Y()});
    }
    else if (curve.GetType() == GeomAbs_Circle && std::abs(curve.Circle().Axis().Direction().Z()) > 1 - 1e-9)
    {
      gp_Circ circle = curve.Circle();
      gp_Pnt c = circle.Location();
      // Con el eje hacia -z el parámetro avanza en sentido horario: el arco antihorario empieza en el final.
      gp_Pnt start = curve.Value(circle.Axis().Direction().Z() > 0 ? u0 : u1);
      double a0 = std::atan2(start.Y() - c.Y(), start.X() - c.X());
      out.insert(out.end(), {visible ? 1.0 : 0.0, 1.0, 5.0, c.X(), c.Y(), circle.Radius(), a0, a0 + (u1 - u0)});
    }
    else
    {
      GCPnts_QuasiUniformDeflection points(curve, deflection, u0, u1);
      if (!points.IsDone() || points.NbPoints() < 2) continue;
      out.insert(out.end(), {visible ? 1.0 : 0.0, 2.0, 2.0 * points.NbPoints()});
      for (int i = 1; i <= points.NbPoints(); i++)
      {
        gp_Pnt p = points.Value(i);
        out.push_back(p.X());
        out.push_back(p.Y());
      }
    }
  }
}
} // namespace

extern "C" {

// API 5 (ronda M3): vistas con líneas ocultas para los planos.
UO_API int uo_hlr(int64_t shape, double dx, double dy, double dz, double xx, double xy, double xz, double deflection, int64_t* blob, int* count)
{
  if (blob) *blob = 0;
  return guarded([&] {
    if (!shape || !blob || !count) return fail(UO_INVALID_ARGUMENT, "asa nula");
    if (!direction(dx, dy, dz) || !direction(xx, xy, xz) || !positive(deflection)) return fail(UO_INVALID_ARGUMENT, "dirección o flecha no válidas");
    gp_Dir view(-dx, -dy, -dz), x(xx, xy, xz);
    if (view.IsParallel(x, 1e-9)) return fail(UO_INVALID_ARGUMENT, "el eje x del papel es paralelo a la vista");
    // La normal de gp_Ax2 apunta al observador; gp_Ax2 ortogonaliza x contra ella.
    HLRAlgo_Projector projector(gp_Ax2(gp::Origin(), view, x));
    Handle(HLRBRep_Algo) algo = new HLRBRep_Algo();
    algo->Add(*asShape(shape));
    algo->Projector(projector);
    algo->Update();
    algo->Hide();
    HLRBRep_HLRToShape result(algo);
    std::vector<double> out;
    hlrEdges(result.VCompound(), true, deflection, out);
    hlrEdges(result.OutLineVCompound(), true, deflection, out);
    hlrEdges(result.HCompound(), false, deflection, out);
    hlrEdges(result.OutLineHCompound(), false, deflection, out);
    auto data = new std::string(reinterpret_cast<const char*>(out.data()), out.size() * sizeof(double));
    *count = static_cast<int>(out.size());
    *blob = reinterpret_cast<int64_t>(data);
    return static_cast<int>(UO_OK);
  });
}

} // extern "C"

// ---- API 6: intercambio con nombres, colores y ensamblaje (ronda C8) ----
namespace
{
struct XNode
{
  int parent = -1;
  int prototype = 0;
  int kind = 1;
  int color = -1;
  gp_Trsf location;
  TDF_Label label;    // la instancia (componente) o la forma libre
  TDF_Label referred; // la pieza o el subensamblaje al que remite
};

struct XDoc
{
  occ::handle<TDocStd_Document> doc;
  occ::handle<XCAFDoc_ShapeTool> shapes;
  occ::handle<XCAFDoc_ColorTool> colors;
  occ::handle<XCAFDoc_MaterialTool> materials;
  std::vector<XNode> nodes;
  std::vector<std::pair<int64_t, TDF_Label>> prototypes; // asa de la forma → su pieza (escritura)
};

XDoc* asDoc(int64_t handle)
{
  return reinterpret_cast<XDoc*>(handle);
}

XDoc* newDoc()
{
  auto x = new XDoc();
  occ::handle<XCAFApp_Application> app = XCAFApp_Application::GetApplication();
  app->NewDocument(TCollection_ExtendedString("MDTV-XCAF"), x->doc);
  XCAFDoc_DocumentTool::SetLengthUnit(x->doc, 1.0, UnitsMethods_LengthUnit_Millimeter);
  x->shapes = XCAFDoc_DocumentTool::ShapeTool(x->doc->Main());
  x->colors = XCAFDoc_DocumentTool::ColorTool(x->doc->Main());
  x->materials = XCAFDoc_DocumentTool::MaterialTool(x->doc->Main());
  return x;
}

void freeDoc(XDoc* x)
{
  if (!x) return;
  if (!x->doc.IsNull())
  {
    occ::handle<XCAFApp_Application> app = XCAFApp_Application::GetApplication();
    app->Close(x->doc);
  }
  delete x;
}

int packColor(const Quantity_Color& c)
{
  double r, g, b;
  c.Values(r, g, b, Quantity_TOC_RGB);
  auto channel = [](double v) { return static_cast<int>(std::lround(std::clamp(v, 0.0, 1.0) * 255.0)); };
  return (channel(r) << 16) | (channel(g) << 8) | channel(b);
}

Quantity_Color unpackColor(int color)
{
  return Quantity_Color(((color >> 16) & 255) / 255.0, ((color >> 8) & 255) / 255.0, (color & 255) / 255.0, Quantity_TOC_RGB);
}

int labelColor(const TDF_Label& label)
{
  Quantity_Color c;
  if (XCAFDoc_ColorTool::GetColor(label, XCAFDoc_ColorSurf, c) || XCAFDoc_ColorTool::GetColor(label, XCAFDoc_ColorGen, c)) return packColor(c);
  return -1;
}

std::string labelName(const TDF_Label& label)
{
  occ::handle<TDataStd_Name> name;
  if (label.IsNull() || !label.FindAttribute(TDataStd_Name::GetID(), name)) return std::string();
  return TCollection_AsciiString(name->Get()).ToCString();
}

void setName(const TDF_Label& label, const char* utf8)
{
  if (utf8 && *utf8) TDataStd_Name::Set(label, TCollection_ExtendedString(utf8, true));
}

void toMatrix(const gp_Trsf& t, double* m)
{
  for (int r = 1; r <= 3; r++)
    for (int c = 1; c <= 4; c++) m[(r - 1) * 4 + (c - 1)] = t.Value(r, c);
}

bool fromMatrix(const double* m, gp_Trsf& t)
{
  for (int i = 0; i < 12; i++)
    if (!(m[i] >= -Limit && m[i] <= Limit)) return false;
  t.SetValues(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11]);
  return true;
}

// Recorre el árbol desde una forma libre o un componente: el padre antes que sus hijos; las piezas repetidas comparten prototipo.
void visit(XDoc& x, const TDF_Label& label, int parent)
{
  XNode node;
  node.parent = parent;
  node.label = label;
  node.referred = label;
  if (XCAFDoc_ShapeTool::IsReference(label))
  {
    XCAFDoc_ShapeTool::GetReferredShape(label, node.referred);
    node.location = XCAFDoc_ShapeTool::GetLocation(label).Transformation();
  }
  node.kind = XCAFDoc_ShapeTool::IsAssembly(node.referred) ? 0 : 1;
  node.color = labelColor(label);
  if (node.color < 0) node.color = labelColor(node.referred);
  int index = static_cast<int>(x.nodes.size());
  node.prototype = index;
  for (int i = 0; i < index; i++)
    if (x.nodes[i].referred == node.referred) { node.prototype = i; break; }
  x.nodes.push_back(node);
  if (node.kind == 0)
  {
    NCollection_Sequence<TDF_Label> components;
    XCAFDoc_ShapeTool::GetComponents(node.referred, components, false);
    for (int i = 1; i <= components.Length(); i++) visit(x, components.Value(i), index);
  }
}

XNode* nodeAt(int64_t doc, int index)
{
  XDoc* x = asDoc(doc);
  if (!x || index < 0 || index >= static_cast<int>(x->nodes.size())) return nullptr;
  return &x->nodes[index];
}

// El nodo pieza o la etiqueta de la pieza a la que remite (la que lleva las caras y el material).
TDF_Label partLabel(int64_t doc, int index)
{
  XNode* n = nodeAt(doc, index);
  return n ? n->referred : TDF_Label();
}
} // namespace

extern "C" {

UO_API int uo_xdoc_new(int64_t* doc)
{
  if (doc) *doc = 0;
  return guarded([&] {
    if (!doc) return fail(UO_INVALID_ARGUMENT, "asa nula");
    std::lock_guard<std::mutex> lock(stepMutex);
    *doc = reinterpret_cast<int64_t>(newDoc());
    return static_cast<int>(UO_OK);
  });
}

UO_API void uo_xdoc_free(int64_t doc)
{
  ScopedTranslator translator;
  try
  {
    std::lock_guard<std::mutex> lock(stepMutex);
    freeDoc(asDoc(doc));
  }
  catch (...) {}
}

UO_API int uo_xdoc_read_step(const char* path, int64_t* doc, int* count)
{
  if (doc) *doc = 0;
  return guarded([&] {
    if (!path || !doc || !count) return fail(UO_INVALID_ARGUMENT, "ruta o asa nula");
    std::lock_guard<std::mutex> lock(stepMutex);
    // El documento se libera en cualquier salida (también si OCCT lanza con un STEP dañado) salvo la buena, que lo entrega.
    struct Owned
    {
      XDoc* p;
      ~Owned() { freeDoc(p); }
    } owned{newDoc()};
    XDoc* x = owned.p;
    STEPCAFControl_Reader reader;
    reader.SetColorMode(true);
    reader.SetNameMode(true);
    reader.SetMatMode(true);
    reader.SetLayerMode(false);
    if (reader.ReadFile(path) != IFSelect_RetDone) return fail(UO_IO_ERROR, std::string("no se pudo leer ") + path + " como STEP");
    if (!reader.Transfer(x->doc)) return fail(UO_INVALID_RESULT, "el STEP no tiene formas que se puedan traducir");
    NCollection_Sequence<TDF_Label> roots;
    x->shapes->GetFreeShapes(roots);
    for (int i = 1; i <= roots.Length(); i++) visit(*x, roots.Value(i), -1);
    if (x->nodes.empty()) return fail(UO_INVALID_RESULT, "el STEP no tiene formas");
    *count = static_cast<int>(x->nodes.size());
    *doc = reinterpret_cast<int64_t>(x);
    owned.p = nullptr;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_node(int64_t doc, int index, int* parent, int* prototype, int* kind, int* color, double* matrix12)
{
  return guarded([&] {
    XNode* n = nodeAt(doc, index);
    if (!n || !parent || !prototype || !kind || !color || !matrix12) return fail(UO_INVALID_ARGUMENT, "asa o nodo no válido");
    *parent = n->parent;
    *prototype = n->prototype;
    *kind = n->kind;
    *color = n->color;
    toMatrix(n->location, matrix12);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_name(int64_t doc, int index, int which, char* buffer, int capacity, int* length)
{
  return guarded([&] {
    XNode* n = nodeAt(doc, index);
    if (!n || (which != 0 && which != 1)) return fail(UO_INVALID_ARGUMENT, "asa o nodo no válido");
    return copyString(labelName(which == 0 ? n->label : n->referred), buffer, capacity, length);
  });
}

UO_API int uo_xdoc_material(int64_t doc, int index, char* buffer, int capacity, int* length, double* density)
{
  return guarded([&] {
    TDF_Label part = partLabel(doc, index);
    if (part.IsNull() || !density) return fail(UO_INVALID_ARGUMENT, "asa o nodo no válido");
    *density = 0;
    std::string name;
    occ::handle<TDataStd_TreeNode> link;
    if (part.FindAttribute(XCAFDoc::MaterialRefGUID(), link) && link->HasFather())
    {
      occ::handle<TCollection_HAsciiString> matName, description, densityName, densityType;
      if (XCAFDoc_MaterialTool::GetMaterial(link->Father()->Label(), matName, description, *density, densityName, densityType) && !matName.IsNull())
        name = matName->ToCString();
    }
    return copyString(name, buffer, capacity, length);
  });
}

UO_API int uo_xdoc_shape(int64_t doc, int index, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    XNode* n = nodeAt(doc, index);
    if (!n || !result || n->kind != 1) return fail(UO_INVALID_ARGUMENT, "el nodo no es una pieza");
    TopoDS_Shape shape = XCAFDoc_ShapeTool::GetShape(n->referred);
    // Sin la ubicación: la lleva el nodo.
    shape.Location(TopLoc_Location());
    return emit(shape, result, false);
  });
}

UO_API int uo_xdoc_face_colors(int64_t doc, int index, int* colors, int capacity, int* count)
{
  return guarded([&] {
    XNode* n = nodeAt(doc, index);
    if (!n || !count || n->kind != 1) return fail(UO_INVALID_ARGUMENT, "el nodo no es una pieza");
    TopoDS_Shape shape = XCAFDoc_ShapeTool::GetShape(n->referred);
    shape.Location(TopLoc_Location());
    ShapeMap faces;
    TopExp::MapShapes(shape, TopAbs_FACE, faces);
    *count = faces.Extent();
    if (!colors || capacity < faces.Extent()) return static_cast<int>(UO_OK); // solo cuántas: se vuelve a llamar con sitio
    std::vector<int> out(faces.Extent(), -1);
    std::vector<bool> own(faces.Extent(), false);
    // Las subformas con etiqueta propia: una cara manda sobre el sólido o la cáscara que la contiene.
    NCollection_Sequence<TDF_Label> subs;
    XCAFDoc_ShapeTool::GetSubShapes(n->referred, subs);
    for (int i = 1; i <= subs.Length(); i++)
    {
      int c = labelColor(subs.Value(i));
      if (c < 0) continue;
      TopoDS_Shape sub = XCAFDoc_ShapeTool::GetShape(subs.Value(i));
      bool isFace = sub.ShapeType() == TopAbs_FACE;
      for (TopExp_Explorer e(sub, TopAbs_FACE); e.More(); e.Next())
      {
        int at = faces.FindIndex(e.Current());
        if (at <= 0 || (own[at - 1] && !isFace)) continue;
        out[at - 1] = c;
        own[at - 1] = own[at - 1] || isFace;
      }
    }
    std::copy(out.begin(), out.end(), colors);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_add(int64_t doc, int parent, int64_t shape, const char* name, int color, const double* matrix12, int* index)
{
  return guarded([&] {
    XDoc* x = asDoc(doc);
    if (!x || !index || parent < -1 || parent >= static_cast<int>(x->nodes.size())) return fail(UO_INVALID_ARGUMENT, "asa o padre no válido");
    if (parent >= 0 && x->nodes[parent].kind != 0) return fail(UO_INVALID_ARGUMENT, "el padre no es un subensamblaje");
    gp_Trsf location;
    if (matrix12 && !fromMatrix(matrix12, location)) return fail(UO_INVALID_ARGUMENT, "ubicación no válida");
    std::lock_guard<std::mutex> lock(stepMutex);
    XNode node;
    node.parent = parent;
    node.kind = shape ? 1 : 0;
    node.color = color;
    node.location = location;
    bool reused = false;
    if (shape)
    {
      for (auto& p : x->prototypes)
        if (p.first == shape) { node.referred = p.second; reused = true; break; }
      if (!reused)
      {
        node.referred = x->shapes->AddShape(*asShape(shape), false, false);
        x->prototypes.emplace_back(shape, node.referred);
      }
    }
    else node.referred = x->shapes->NewShape();
    if (!reused) setName(node.referred, name);
    if (parent >= 0)
    {
      node.label = x->shapes->AddComponent(x->nodes[parent].referred, node.referred, TopLoc_Location(location));
      setName(node.label, name);
    }
    else node.label = node.referred;
    if (color >= 0) x->colors->SetColor(node.label, unpackColor(color), XCAFDoc_ColorSurf);
    int at = static_cast<int>(x->nodes.size());
    node.prototype = at;
    for (int i = 0; i < at; i++)
      if (x->nodes[i].referred == node.referred) { node.prototype = i; break; }
    x->nodes.push_back(node);
    *index = at;
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_face_color(int64_t doc, int index, int face, int color)
{
  return guarded([&] {
    XDoc* x = asDoc(doc);
    XNode* n = nodeAt(doc, index);
    if (!n || n->kind != 1 || color < 0) return fail(UO_INVALID_ARGUMENT, "nodo o color no válido");
    TopoDS_Shape shape = XCAFDoc_ShapeTool::GetShape(n->referred);
    ShapeMap faces;
    TopExp::MapShapes(shape, TopAbs_FACE, faces);
    if (face < 1 || face > faces.Extent()) return fail(UO_INVALID_ARGUMENT, "cara fuera de rango");
    std::lock_guard<std::mutex> lock(stepMutex);
    TDF_Label sub = x->shapes->AddSubShape(n->referred, faces.FindKey(face));
    if (sub.IsNull()) return fail(UO_OPERATION_FAILED, "no se pudo nombrar la cara");
    x->colors->SetColor(sub, unpackColor(color), XCAFDoc_ColorSurf);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_set_material(int64_t doc, int index, const char* name, double density)
{
  return guarded([&] {
    XDoc* x = asDoc(doc);
    XNode* n = nodeAt(doc, index);
    if (!n || n->kind != 1 || !name || !*name || !(density >= 0 && density <= Limit)) return fail(UO_INVALID_ARGUMENT, "nodo, nombre o densidad no válidos");
    std::lock_guard<std::mutex> lock(stepMutex);
    occ::handle<TCollection_HAsciiString> matName = new TCollection_HAsciiString(name);
    x->materials->SetMaterial(n->referred, matName, new TCollection_HAsciiString(""), density,
                              new TCollection_HAsciiString("density"), new TCollection_HAsciiString("POSITIVE_RATIO_MEASURE"));
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_xdoc_write_step(int64_t doc, const char* path, int schema)
{
  return guarded([&] {
    XDoc* x = asDoc(doc);
    if (!x || !path || (schema != UO_STEP_AP214 && schema != UO_STEP_AP242)) return fail(UO_INVALID_ARGUMENT, "asa, ruta o esquema no válido");
    if (x->nodes.empty()) return fail(UO_INVALID_ARGUMENT, "el documento está vacío");
    std::lock_guard<std::mutex> lock(stepMutex);
    x->shapes->UpdateAssemblies();
    DESTEP_Parameters parameters;
    parameters.WriteSchema = schema == UO_STEP_AP242 ? DESTEP_Parameters::WriteMode_StepSchema_AP242DIS : DESTEP_Parameters::WriteMode_StepSchema_AP214IS;
    parameters.WriteUnit = UnitsMethods_LengthUnit_Millimeter;
    STEPCAFControl_Writer writer;
    writer.SetColorMode(true);
    writer.SetNameMode(true);
    writer.SetMaterialMode(true);
    if (!writer.Transfer(x->doc, parameters, STEPControl_AsIs)) return fail(UO_OPERATION_FAILED, "no se pudo traducir el documento a STEP");
    if (writer.Write(path) != IFSelect_RetDone) return fail(UO_IO_ERROR, std::string("no se pudo escribir ") + path);
    return static_cast<int>(UO_OK);
  });
}

UO_API int uo_make_mesh_shape(const double* xyz, int vertexCount, const int* triangles, int triangleCount, int mode, int64_t* result)
{
  if (result) *result = 0;
  return guarded([&] {
    if (!xyz || !triangles || !result || vertexCount < 3 || triangleCount < 1 || (mode != 0 && mode != 1)) return fail(UO_INVALID_ARGUMENT, "malla vacía o modo no válido");
    for (int i = 0; i < 3 * vertexCount; i++)
      if (!(xyz[i] >= -Limit && xyz[i] <= Limit)) return fail(UO_INVALID_ARGUMENT, "coordenada no válida");
    for (int i = 0; i < 3 * triangleCount; i++)
      if (triangles[i] < 0 || triangles[i] >= vertexCount) return fail(UO_INVALID_ARGUMENT, "índice de vértice fuera de rango");
    auto point = [&](int i) { return gp_Pnt(xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]); };
    BRep_Builder builder;
    if (mode == 1)
    {
      occ::handle<Poly_Triangulation> mesh = new Poly_Triangulation(vertexCount, triangleCount, false);
      for (int i = 0; i < vertexCount; i++) mesh->SetNode(i + 1, point(i));
      for (int t = 0; t < triangleCount; t++) mesh->SetTriangle(t + 1, Poly_Triangle(triangles[3 * t] + 1, triangles[3 * t + 1] + 1, triangles[3 * t + 2] + 1));
      TopoDS_Face face;
      builder.MakeFace(face, mesh);
      return emit(face, result, false);
    }
    // Facetado: un vértice por punto, una arista por lado (compartida por sus dos triángulos) y una cara plana por triángulo.
    std::vector<TopoDS_Vertex> vertices(vertexCount);
    for (int i = 0; i < vertexCount; i++) builder.MakeVertex(vertices[i], point(i), 1e-7);
    NCollection_DataMap<int64_t, TopoDS_Edge> edges;
    TopoDS_Shell shell;
    builder.MakeShell(shell);
    int faces = 0;
    for (int t = 0; t < triangleCount; t++)
    {
      int v[3] = {triangles[3 * t], triangles[3 * t + 1], triangles[3 * t + 2]};
      gp_Vec n = gp_Vec(point(v[0]), point(v[1])).Crossed(gp_Vec(point(v[0]), point(v[2])));
      if (v[0] == v[1] || v[1] == v[2] || v[0] == v[2] || n.Magnitude() < 1e-12) continue; // triángulo degenerado
      TopoDS_Wire wire;
      builder.MakeWire(wire);
      for (int k = 0; k < 3; k++)
      {
        int a = v[k], b = v[(k + 1) % 3];
        int64_t key = static_cast<int64_t>(std::min(a, b)) * vertexCount + std::max(a, b);
        if (!edges.IsBound(key))
          edges.Bind(key, BRepBuilderAPI_MakeEdge(vertices[std::min(a, b)], vertices[std::max(a, b)]).Edge());
        TopoDS_Edge e = edges.Find(key);
        builder.Add(wire, a < b ? e : TopoDS::Edge(e.Reversed()));
      }
      wire.Closed(true);
      BRepBuilderAPI_MakeFace face(gp_Pln(point(v[0]), gp_Dir(n)), wire, true);
      if (!face.IsDone()) continue;
      builder.Add(shell, face.Face());
      faces++;
    }
    if (faces == 0) return fail(UO_INVALID_RESULT, "la malla solo tiene triángulos degenerados");
    shell.Closed(BRep_Tool::IsClosed(shell));
    if (!shell.Closed()) return emit(shell, result, false);
    TopoDS_Solid solid;
    builder.MakeSolid(solid);
    builder.Add(solid, shell);
    return emit(solid, result, false);
  });
}

} // extern "C"
