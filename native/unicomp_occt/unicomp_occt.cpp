// Envoltorio C de Open CASCADE para Unicomp (ver unicomp_occt.h). Compilado con /EHa: un acceso indebido llega como excepción.
#define UNICOMP_OCCT_BUILD
#include "unicomp_occt.h"

#include <windows.h>
#include <eh.h>

#include <cstdio>
#include <cstring>
#include <initializer_list>
#include <mutex>
#include <new>
#include <string>
#include <vector>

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
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!a || !b || !result || op < UO_FUSE || op > UO_COMMON) return fail(UO_INVALID_ARGUMENT, "argumentos de la booleana");
    const TopoDS_Shape& left = *asShape(a);
    const TopoDS_Shape& right = *asShape(b);
    TopoDS_Shape shape;
    bool errors = false;
    if (op == UO_FUSE) { BRepAlgoAPI_Fuse algo(left, right); errors = algo.HasErrors(); if (!errors) shape = algo.Shape(); }
    else if (op == UO_CUT) { BRepAlgoAPI_Cut algo(left, right); errors = algo.HasErrors(); if (!errors) shape = algo.Shape(); }
    else { BRepAlgoAPI_Common algo(left, right); errors = algo.HasErrors(); if (!errors) shape = algo.Shape(); }
    if (errors) return fail(UO_OPERATION_FAILED, "la booleana no se pudo calcular");
    return emit(shape, result);
  });
}

UO_API int uo_prism(int64_t profile, double dx, double dy, double dz, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!profile || !result || !direction(dx, dy, dz)) return fail(UO_INVALID_ARGUMENT, "la extrusión necesita un perfil y una dirección no nula");
    BRepPrimAPI_MakePrism prism(*asShape(profile), gp_Vec(dx, dy, dz));
    if (!prism.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo extruir el perfil");
    return emit(prism.Shape(), result);
  });
}

UO_API int uo_revolve(int64_t profile, double px, double py, double pz, double ax, double ay, double az, double angle, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!profile || !result || !coordinates({px, py, pz}) || !direction(ax, ay, az) || !(angle > 0) || angle > 2 * 3.14159265358979323846 + 1e-12) return fail(UO_INVALID_ARGUMENT, "la revolución necesita un perfil y un ángulo entre 0 y 2π");
    BRepPrimAPI_MakeRevol revol(*asShape(profile), gp_Ax1(gp_Pnt(px, py, pz), gp_Dir(ax, ay, az)), angle);
    if (!revol.IsDone()) return fail(UO_OPERATION_FAILED, "no se pudo hacer la revolución");
    return emit(revol.Shape(), result);
  });
}

UO_API int uo_fillet(int64_t shape, const int* edges, int count, double radius, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!shape || !edges || count < 1 || !result || !positive(radius)) return fail(UO_INVALID_ARGUMENT, "el redondeo necesita aristas y un radio positivo");
    ShapeMap map;
    TopExp::MapShapes(*asShape(shape), TopAbs_EDGE, map);
    BRepFilletAPI_MakeFillet fillet(*asShape(shape));
    for (int i = 0; i < count; ++i)
    {
      if (edges[i] < 1 || edges[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de arista fuera de rango");
      fillet.Add(radius, TopoDS::Edge(map(edges[i])));
    }
    fillet.Build();
    if (!fillet.IsDone()) return fail(UO_OPERATION_FAILED, "el redondeo no cabe en las aristas elegidas");
    return emit(fillet.Shape(), result);
  });
}

UO_API int uo_chamfer(int64_t shape, const int* edges, int count, double distance, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!shape || !edges || count < 1 || !result || !positive(distance)) return fail(UO_INVALID_ARGUMENT, "el chaflán necesita aristas y una distancia positiva");
    ShapeMap map;
    TopExp::MapShapes(*asShape(shape), TopAbs_EDGE, map);
    BRepFilletAPI_MakeChamfer chamfer(*asShape(shape));
    for (int i = 0; i < count; ++i)
    {
      if (edges[i] < 1 || edges[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de arista fuera de rango");
      chamfer.Add(distance, TopoDS::Edge(map(edges[i])));
    }
    chamfer.Build();
    if (!chamfer.IsDone()) return fail(UO_OPERATION_FAILED, "el chaflán no cabe en las aristas elegidas");
    return emit(chamfer.Shape(), result);
  });
}

UO_API int uo_shell(int64_t shape, const int* faces, int count, double thickness, int64_t* result)
{
  if (result) *result = 0; // nunca un asa basura en C#, aunque falle
  return guarded([&] {
    if (!shape || (count > 0 && !faces) || count < 0 || !result || !positive(thickness)) return fail(UO_INVALID_ARGUMENT, "el vaciado necesita un espesor positivo");
    ShapeMap map;
    TopExp::MapShapes(*asShape(shape), TopAbs_FACE, map);
    NCollection_List<TopoDS_Shape> removed;
    for (int i = 0; i < count; ++i)
    {
      if (faces[i] < 1 || faces[i] > map.Extent()) return fail(UO_INVALID_ARGUMENT, "índice de cara fuera de rango");
      removed.Append(map(faces[i]));
    }
    BRepOffsetAPI_MakeThickSolid thick;
    thick.MakeThickSolidByJoin(*asShape(shape), removed, -thickness, 1e-3);
    if (!thick.IsDone()) return fail(UO_OPERATION_FAILED, "el vaciado no se pudo hacer con ese espesor");
    return emit(thick.Shape(), result);
  });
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
