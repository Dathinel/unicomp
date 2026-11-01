using System.Numerics;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Geometry;

/// <summary>Cámara que orbita alrededor de un punto (y arriba, mano derecha); matrices listas para Direct3D con <c>row_major</c> en HLSL.</summary>
public sealed class OrbitCamera
{
    public const float MinDistance = 0.2f;
    public const float MaxDistance = 50f;
    private const float MaxPitch = MathF.PI / 2 - 0.01f;

    public Vec3 Target { get; set; }

    /// <summary>Giro horizontal en radianes.</summary>
    public float Yaw { get; set; } = 0.6f;

    /// <summary>Elevación en radianes, acotada para no pasar por el cenit.</summary>
    public float Pitch { get; set; } = 0.5f;

    public float Distance { get; set; } = 4f;

    public float FieldOfView { get; set; } = MathF.PI / 4;

    public Vec3 Position => Target + Distance * Direction;

    private Vec3 Direction => new(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));

    private Vec3 Right => Vec3.Normalize(Vec3.Cross(Vec3.UnitY, Direction));

    private Vec3 Up => Vec3.Cross(Direction, Right);

    /// <summary>Gira con el arrastre del ratón, en radianes.</summary>
    public void Orbit(float deltaYaw, float deltaPitch)
    {
        Yaw += deltaYaw;
        Pitch = Math.Clamp(Pitch + deltaPitch, -MaxPitch, MaxPitch);
    }

    /// <summary>Acerca (<paramref name="steps"/> &gt; 0) o aleja; cada paso es un 10 %.</summary>
    public void Zoom(float steps) =>
        Distance = Math.Clamp(Distance * MathF.Pow(0.9f, steps), MinDistance, MaxDistance);

    /// <summary>Desplaza el objetivo en el plano de la pantalla; las deltas van en fracción del alto visible.</summary>
    public void Pan(float deltaX, float deltaY)
    {
        float visibleHeight = 2 * Distance * MathF.Tan(FieldOfView / 2);
        Target += (-deltaX * Right + deltaY * Up) * visibleHeight;
    }

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vec3.UnitY);

    public Matrix4x4 Projection(float aspect) =>
        Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, aspect, 0.05f, 200f);
}
