using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Views.Team;

/// <summary>
/// Lo que el 3D y el esquema pintan al comparar (§8.3): la versión vieja, qué le pasó a cada objeto (por Uid o id) y el deslizador
/// entre las dos (0, la versión; 1, ahora): lo movido se pinta entre sus dos sitios, lo añadido en verde, lo cambiado en ámbar y lo
/// quitado en rojo fantasma en su sitio de la versión.
/// </summary>
internal sealed record DiffOverlay(Assembly Old, IReadOnlyDictionary<string, ChangeKind> Marks, double Mix);
