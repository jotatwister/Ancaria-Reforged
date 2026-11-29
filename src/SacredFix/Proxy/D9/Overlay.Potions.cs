using System;
using SacredFix.Core;

namespace SacredFix.Proxy.D9;

/// <summary>
/// Número de pociones de cada tipo sobre sus botones de la barra ([Hud] PotionCount). Si no hay ninguna, no se dibuja
/// nada (el juego ya pone el botón vacío).
///
/// La barra (cUI_Taskbar2 = cUI_Manager.windows[0]) actualiza sus 5 botones en 0x6E3C30: para el tipo k = 1..5 llama a
/// cInventoryEntry::getPotionRef (0x5DA8C0) y dibuja el botón lleno (barra + 0x258 + (k−1)·0xBC) o el vacío (+0x3AC).
/// getPotionRef recorre la rejilla del inventario: ancho word +0x115C, alto word +0x115E, casilla i con el id del objeto
/// en inv + (i + 2)·0xC; objeto con 0x5FE000 (thiscall [0xAD5C40], id) y su tipo de poción con 0x43F760 (thiscall
/// [0xAAB5E4], tipo del objeto +0x10). Aquí se hace lo mismo, pero contando. Inventario: [0xAD4448] + [barra+0x158]·0x1180.
/// </summary>
internal static unsafe partial class Overlay
{
    public static bool PotionCount { get; private set; } = true;
    public static void SetPotionCount(bool on) => PotionCount = on;

    private static readonly int[] _potCount = new int[5];
    private static readonly float[] _potX = new float[5], _potY = new float[5], _potH = new float[5];
    private static int _potFrames;
    private static bool _potLogged;
    private static readonly System.Collections.Generic.HashSet<int> _potSeen = new();

    /// <summary>Cuenta las pociones (cada 10 llamadas) y coloca los botones. Devuelve si hay algo que dibujar.</summary>
    private static bool CollectPotions()
    {
        try
        {
            nint mgr = *(nint*)0x17EEBBC, invs = *(nint*)0xAD4448, om = *(nint*)0xAD5C40, types = *(nint*)0xAAB5E4;
            if (mgr == 0 || invs == 0 || om == 0 || types == 0 || (*(uint*)(mgr + 8) & 0x04) == 0) return false;
            nint bar = *(nint*)(mgr + 0x80);
            if (bar == 0 || (*(uint*)(bar + 0x10) & 1) == 0) return false;
            int player = *(ushort*)(bar + 0x158);
            if (player >= 0x20) return false;

            if (_potFrames-- <= 0)
            {
                _potFrames = 10;
                nint inv = invs + player * 0x1180;
                int w = *(ushort*)(inv + 0x115C), h = *(ushort*)(inv + 0x115E);
                Array.Clear(_potCount);
                if (w > 0 && h > 0 && w * h <= 0x400)
                {
                    _potSeen.Clear();
                    var get = (delegate* unmanaged[Thiscall]<nint, int, nint>)0x5FE000;
                    var potType = (delegate* unmanaged[Thiscall]<nint, int, int>)0x43F760;
                    for (int i = 0; i < w * h; i++)
                    {
                        int id = *(int*)(inv + ((i & 0xFFFF) + 2) * 0xC);
                        if (id == 0 || !_potSeen.Add(id)) continue; // (un objeto grande ocupa varias casillas)
                        nint obj = get(om, id);
                        if (obj == 0) continue;
                        int t = potType(types, *(int*)(obj + 0x10));
                        if (t >= 1 && t <= 5) _potCount[t - 1]++;
                    }
                }
            }

            bool any = false;
            for (int k = 0; k < 5; k++)
            {
                if (_potCount[k] <= 0) continue;
                nint b = bar + 0x258 + k * 0xBC;
                float bw = *(short*)(b + 0x2C), bh = *(short*)(b + 0x2E);
                if (!(bw > 4 && bw < 200 && bh > 4 && bh < 200)) { _potCount[k] = 0; continue; }
                float ax = *(int*)(b + 0x24), ay = *(int*)(b + 0x28);
                for (nint p = *(nint*)(b + 0x50), guard = 0; p != 0 && guard < 8; p = *(nint*)(p + 0x50), guard++)
                { ax += *(int*)(p + 0x24); ay += *(int*)(p + 0x28); }
                // esquina inferior derecha del botón (lienzo de 1024x768)
                _potX[k] = ax + bw; _potY[k] = ay + bh; _potH[k] = bh;
                any = true;
            }
            if (any && !_potLogged)
            {
                _potLogged = true;
                var sb = new System.Text.StringBuilder("D9: pociones sobre la barra (tipo: cantidad en esquina x,y, alto):");
                for (int k = 0; k < 5; k++) if (_potCount[k] > 0) sb.Append($" {k + 1}: {_potCount[k]} en {_potX[k]:0},{_potY[k]:0} ({_potH[k]:0})");
                Log.Info(sb.ToString());
            }
            return any;
        }
        catch { return false; }
    }

    private static void AddPotions(float sx, float sy, float shadow)
    {
        if (!CollectPotions()) return;
        float sh = MathF.Max(1f, MathF.Round(shadow));
        for (int k = 0; k < 5; k++)
        {
            if (_potCount[k] <= 0) continue;
            string s = _potCount[k].ToString();
            float cell = MathF.Max(9f, _potH[k] * 0.36f) * sy;
            float x = (_potX[k] + UiCanvas.Left) * sx - SharpWidth(s, cell) - 2 * sy;
            float y = _potY[k] * sy - SharpCell(cell) - 1 * sy;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (dx != 0 || dy != 0) SharpText(s, x + dx * sh, y + dy * sh, cell, 0xE0000000);
            SharpText(s, x, y, cell, 0xFFFFFFFF);
        }
    }
}
