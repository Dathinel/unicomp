using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Services.Capture;

/// <summary>Cámaras de las capturas: la caja llena la imagen (<see cref="OrbitCamera.Frame"/> encuadra su esfera y deja la escena en un tercio del ancho).</summary>
public static class CaptureCamera
{
    /// <summary>Parte del alto y del ancho de la imagen que ocupa la caja.</summary>
    public const float Fill = 0.92f;

    /// <summary>Perspectiva con el giro y la elevación dados en grados (por omisión, los de la app al abrir).</summary>
    public static OrbitCamera Perspective(Aabb box, float aspect, float? azimuth = null, float? elevation = null)
    {
        var camera = new OrbitCamera();
        if (azimuth is { } a) camera.Yaw = a * MathF.PI / 180;
        if (elevation is { } e) camera.Pitch = e * MathF.PI / 180;
        Fit(camera, box, aspect);
        return camera;
    }

    /// <summary>Cenital ortográfica, con la protoboard a lo ancho.</summary>
    public static OrbitCamera Top(Aabb box, float aspect)
    {
        var camera = new OrbitCamera();
        camera.TopView();
        Fit(camera, box, aspect);
        return camera;
    }

    /// <summary>Apunta al centro de la caja y pone la cámara a la distancia mínima a la que sus ocho esquinas entran en <see cref="Fill"/> de la imagen.</summary>
    public static void Fit(OrbitCamera camera, Aabb box, float aspect)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var (min, max) = (box.Min.ToNumerics(), box.Max.ToNumerics());
        camera.Target = (min + max) / 2;
        camera.Distance = 1;
        float tan = MathF.Tan(camera.FieldOfView / 2) * Fill;
        float distance = 0;
        for (int i = 0; i < 8; i++)
        {
            var corner = Vec3.Transform(new Vec3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), camera.View);
            // Con la cámara a 1 del objetivo, la esquina queda a -corner.Z del ojo: toward es lo que se le acerca desde el objetivo.
            float toward = 1 + corner.Z;
            float size = MathF.Max(MathF.Abs(corner.X) / aspect, MathF.Abs(corner.Y)) / tan;
            distance = MathF.Max(distance, MathF.Max(camera.Orthographic ? size : size + toward, toward + 2 * OrbitCamera.Near));
        }

        camera.Distance = Math.Clamp(distance, OrbitCamera.MinDistance, OrbitCamera.MaxDistance);
    }
}
