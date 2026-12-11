// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Warnings;

/// <summary>Un aviso explicado para el panel Avisos (diseno.md §3.6): título corto, qué pasa (el mensaje de la regla, con sus cifras), por qué y cómo arreglarlo.</summary>
public sealed record WarningExplanation(string Title, string What, string Why, string How);

/// <summary>Título, porqué y cómo de cada regla de <see cref="WarningRules"/> (y <see cref="Editor.WireColorPolicy"/>) por <see cref="CircuitWarning.Code"/>; el qué lo trae el propio aviso. La prueba de cobertura exige una entrada por cada código que las reglas emiten.</summary>
public static class WarningTexts
{
    private static readonly Dictionary<string, (string Title, string Why, string How)> Texts = new(StringComparer.Ordinal)
    {
        ["DIP_CANAL"] = ("Integrado sin cruzar el canal",
            "Las cinco filas de cada columna están unidas por dentro: con las dos hileras de patas en el mismo lado, cada pin queda en corto con el de enfrente.",
            "Colócalo a caballo del canal central, con una hilera de patas en la fila e y la otra en la f."),
        ["PIN_A_MEDIAS"] = ("Pata fuera de un hueco",
            "Una pata que no entra en un hueco no toca ninguna tira: el circuito queda abierto por ahí aunque parezca montado.",
            "Mueve la pieza para que todas las patas caigan en huecos, o sepárale las patas al paso de la protoboard."),
        ["SALIDA_CONTRA_SALIDA"] = ("Dos salidas unidas",
            "Cada salida intenta imponer su propia tensión; si una pone 1 y la otra 0, la corriente entre ellas puede quemar los dos pines.",
            "Desconecta una de las dos salidas; si las necesitas en el mismo punto, pon una resistencia entre ellas o usa una entrada."),
        ["SOBRETENSION_PIN"] = ("Tensión mayor de la admitida",
            "El pin solo aguanta hasta su tensión máxima; por encima se perfora el aislamiento interno y el chip se daña.",
            "Alimenta esa parte desde una tensión menor o pon un divisor de tensión (dos resistencias) antes del pin."),
        ["SOBRECORRIENTE_SALIDA"] = ("Salida sobrecargada",
            "El pin de alimentación de la placa solo puede dar la corriente de su regulador: si el circuito le pide más, la tensión cae y el regulador se calienta o la placa se reinicia.",
            "Alimenta la carga desde una fuente aparte (uniendo las masas) o reduce el consumo: resistencias mayores, menos LED encendidos a la vez."),
        ["MICRO_CERRADO"] = ("El micro dejó de correr",
            "El firmware de este micro corre en un proceso aparte (el emulador): si ese proceso se cierra, se cuelga o manda datos que no cumplen el protocolo, el micro se suelta y sus pines quedan al aire, pero el resto del circuito sigue.",
            "Lee la causa del aviso; Reiniciar abre el micro otra vez desde su arranque. Si se repite, revisa el firmware o reinstala el módulo del emulador."),
        ["SIMULACION_ERROR"] = ("La simulación se paró",
            "Unicomp encontró un error propio mientras simulaba (no es un fallo de tu circuito) y paró la simulación en vez de cerrarse.",
            "Lee la causa del aviso; Reiniciar arma la simulación de nuevo. Si se repite con el mismo montaje, guárdalo y repórtalo."),
        ["MICRO_SIN_ABRIR"] = ("El micro no arrancó",
            "Para correr el firmware hace falta el módulo del emulador de esa placa y una imagen válida: sin ellos el micro queda sin emular.",
            "Instala el módulo o indica su carpeta en Preferencias › Micros y física, y vuelve a compilar el firmware."),
        ["MICRO_FRONTERA"] = ("Pin del micro mal usado",
            "Lo que el firmware pide a sus pines no cuadra con lo que tienen conectado: una entrada al aire lee un valor al azar en la placa real, y los pines de la flash o del USB ya están ocupados.",
            "Conecta la entrada a algo (o activa su pull-up), cambia el pin por uno libre, o quita lo que choca con el pin."),
        ["MICRO_BUS"] = ("Bus I²C que no contesta",
            "El I²C solo funciona con pull-ups en SDA y SCL, a la tensión del micro, con los dispositivos alimentados y cada uno en su propia dirección; si falla algo, nadie contesta (NACK) y el firmware no encuentra el sensor.",
            "Pon resistencias de pull-up de 4,7 kΩ de SDA y SCL a 3V3, alimenta el sensor y comprueba que no haya dos con la misma dirección."),
        ["MICRO_AVISO"] = ("Aviso de la emulación",
            "La emulación avisa de lo que no puede hacer igual que la placa (un lazo muy rápido sin un núcleo libre, un dato que esta versión no conoce): el resultado puede diferir del real.",
            "Lee el aviso; si habla de núcleos, cierra programas pesados mientras simulas."),
        ["CORTO"] = ("Cortocircuito",
            "La alimentación y la masa están unidas sin ninguna carga en medio: la corriente solo la limita la fuente y se calienta hasta fallar.",
            "Busca el cable o la tira que une los dos rieles y quítalo; entre + y − siempre tiene que haber una carga."),
        ["SIN_GND_COMUN"] = ("Masas separadas",
            "Las tensiones se miden respecto a la masa: con dos masas sin unir, cada parte del circuito tiene su propio cero y las señales entre ellas no significan nada.",
            "Une las masas de todos los módulos y de la fuente con un cable al mismo riel."),
        ["LED_SIN_RESISTENCIA"] = ("LED sin resistencia",
            "El LED no limita la corriente: en directa deja pasar toda la que da la fuente, muy por encima de sus 20 mA, y se quema en segundos.",
            "Pon una resistencia en serie (220 Ω o más con 5 V) entre la alimentación y el ánodo."),
        ["LED_INVERTIDO"] = ("LED al revés",
            "El LED solo conduce del ánodo (pata larga) al cátodo; al revés bloquea y no luce.",
            "Gíralo 180° para que el ánodo mire a la alimentación y el cátodo a la masa."),
        ["ELECTROLITICO_INVERTIDO"] = ("Condensador al revés",
            "Los electrolíticos tienen polaridad: con el positivo a masa el óxido interno se descompone, se calienta y puede reventar.",
            "Gíralo: la pata larga (+) a la tensión más alta y la banda marcada (−) a la masa."),
        ["FUENTES_ENFRENTADAS"] = ("Dos fuentes enfrentadas",
            "Cada fuente intenta imponer su tensión en la red; con dos distintas unidas, la corriente entre ellas solo la limita el cable y calienta las dos.",
            "Separa las salidas en redes distintas; para sumar corriente usa dos fuentes iguales con diodos, nunca distintas en el mismo punto."),
        ["FUENTE_SIN_GND"] = ("Fuente sin masa",
            "Las tensiones se miden contra una referencia: una fuente cuyo modelo no tiene pin de masa no puede crear sus salidas en el simulador.",
            "Revisa el modelo en build/electrico.json: una fuente necesita al menos un pin con papel Ground."),
        ["PIEZA_PUENTEADA"] = ("Pieza puentada",
            "Con dos patas en la misma tira o red, la pieza queda cortocircuitada: la corriente pasa por la unión y la pieza no hace su función.",
            "Separa las patas en tiras distintas (a caballo del canal si es un integrado) o quita el cable que las une."),
        ["VALOR_NO_VALIDO"] = ("Valor sin sentido",
            "Una resistencia, capacidad o inductancia de cero o negativa no existe: el simulador la cambia por el mínimo, que dista del valor real.",
            "Corrige el valor de la pieza en el inspector (por ejemplo 220 Ω, 100 nF)."),
        ["AVISOS_FALLO"] = ("Avisos sin calcular",
            "El análisis de avisos terminó con un fallo interno, así que la lista puede estar incompleta aunque el montaje tenga problemas.",
            "Edita cualquier cosa para reintentar; si se repite, guarda el montaje y reporta el fallo."),
        ["LED_INVERSA"] = ("LED con demasiada inversa",
            "Al revés el LED bloquea, pero solo hasta unos 5 V: por encima su unión se perfora y queda quemado aunque luego lo gires.",
            "Gíralo para que el ánodo (pata larga) mire al positivo; si la inversa es a propósito, pon un diodo en antiparalelo."),
        ["ELECTROLITICO_INVERSA"] = ("Electrolítico en inversa",
            "Un electrolítico solo aguanta alrededor de 1 V al revés: con más, el óxido interno se descompone, el condensador se calienta, se hincha y puede reventar.",
            "Gíralo: la pata larga (+) hacia la tensión más alta y la franja (−) hacia la masa."),
        ["SOBRETENSION_CONDENSADOR"] = ("Condensador con tensión de más",
            "Cada condensador lleva impresa su tensión máxima; por encima el dieléctrico se perfora y queda en corto.",
            "Usa uno de tensión mayor (con margen: al menos 1,5 veces la del circuito)."),
        ["VGS_MOSFET"] = ("Vgs del MOSFET de más",
            "La puerta está aislada por una capa de óxido finísima que se perfora por encima de su Vgs máxima (unos ±20 V); el transistor queda inútil.",
            "Baja la tensión de puerta con un divisor de resistencias o sujétala con un zener de 12 a 15 V entre puerta y fuente."),
        ["SOBRECORRIENTE_PIEZA"] = ("Transistor con corriente de más",
            "Un transistor solo deja pasar su corriente máxima; por encima se calienta y se destruye en poco tiempo.",
            "Pon la carga en serie con el colector o el drenador y, si pide más, usa un transistor más grande."),
        ["POTENCIA_RESISTENCIA"] = ("Resistencia con potencia de más",
            "Una resistencia disipa como calor V·I; por encima de su potencia nominal (1/4 W la común) se pone al rojo y se abre.",
            "Usa una resistencia de más ohmios o de más vatios."),
        ["ZENER_SOBRECORRIENTE"] = ("Zener con corriente de más",
            "El zener sujeta la tensión dejando pasar lo que sobra; sin una resistencia que lo limite, esa corriente lo quema.",
            "Pon una resistencia en serie que deje la corriente por debajo de su máximo."),
        ["SOBRECORRIENTE_PIN"] = ("Pin del micro sobrecargado",
            "Un pin de un microcontrolador solo da o recibe unos 20 mA; más corriente quema la salida y a veces el chip entero.",
            "Pon una resistencia en serie o mueve la carga con un transistor."),
        [Editor.WireColorPolicy.Code] = ("Color de cable confuso",
            "El rojo se reserva para la alimentación y el negro para la masa: así el montaje se sigue de un vistazo y no se cruzan al revisarlo.",
            "Cambia el color del cable a negro desde el inspector o el menú del cable."),
    };

    /// <summary>Códigos con explicación.</summary>
    public static IReadOnlyCollection<string> Codes => Texts.Keys;

    /// <summary>Falla si la regla no tiene textos: la prueba de cobertura lo impide.</summary>
    public static WarningExplanation Explain(CircuitWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        if (!Texts.TryGetValue(warning.Code, out var t)) throw new KeyNotFoundException($"El aviso {warning.Code} no tiene explicación en WarningTexts.");
        return new WarningExplanation(t.Title, warning.Message, t.Why, t.How);
    }
}
