using System;
using System.IO;
using System.Runtime.InteropServices;
using SacredFix.Core;
using SacredFix.Native;

namespace SacredFix.Proxy.D9;

/// <summary>
/// Reproductor de vídeos propio ([Display] VideoPlayer=1, con la capa D3D9/D3D11).
///
/// El juego prepara cada vídeo en 0x6A0D80 (cdecl: nombre del fichero, IDirectDraw, &amp;stream) con DirectShow
/// (amstream) y lo pinta con su bucle 0x6A0EA0 a través de las interfaces antiguas de DirectDraw que imita la capa. En
/// algunos equipos eso sale en negro y deja el juego colgado. Aquí las 10 llamadas a 0x6A0D80 pasan a
/// <see cref="Prepare"/>: el vídeo se reproduce entero con Media Foundation (imagen RGB32 con el procesador de vídeo
/// de Windows y sonido PCM por waveOut), se pinta con el motor de la capa al presentar, y luego se devuelve «sin
/// stream», con lo que el juego no hace nada más (como con D3D9Videos=0). Esc, espacio o un clic lo saltan, como en el
/// juego.
/// </summary>
internal static unsafe class VideoPlayer
{
    private const int E_FAIL = unchecked((int)0x80004005);

    // ---- Media Foundation ----
    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(nint* attr, uint size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(nint* type);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, nint attr, nint* reader);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint coinit);
    // ---- sonido ----
    [DllImport("winmm.dll")] private static extern int waveOutOpen(nint* hwo, uint dev, byte* fmt, nint cb, nint inst, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint hwo, nint hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint hwo, nint hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint hwo, nint hdr, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint hwo);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint hwo);
    [DllImport("winmm.dll")] private static extern int waveOutPause(nint hwo);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(nint hwo);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(nint hwo, uint* mmt, uint size);
    // ---- ventana ----
    [DllImport("user32.dll")] private static extern int PeekMessageW(nint* msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern int TranslateMessage(nint* msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(nint* msg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("kernel32.dll")] private static extern int QueryPerformanceCounter(long* c);
    [DllImport("kernel32.dll")] private static extern int QueryPerformanceFrequency(long* f);

    private static readonly nint[] Sites = { 0x6A15F1, 0x6A1811, 0x6A18C2, 0x6A1976, 0x6A1A2F, 0x6A1AF4, 0x6A1BAD, 0x6A1C66, 0x6A1D1F, 0x6A1DD8 };
    private static bool _mfReady, _mfFailed;

    // fotograma en pantalla (lo dibuja Draw al presentar)
    private static bool _active;
    private static nint _frameTex, _blackTex;
    private static int _vw, _vh;

    public static void Install()
    {
        int n = 0;
        nint stub = (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint*, int>)&Prepare;
        foreach (nint site in Sites)
        {
            if (*(byte*)site != 0xE8 || site + 5 + *(int*)(site + 1) != 0x6A0D80) { Log.Warn($"Vídeo: 0x{site:X} no llama a 0x6A0D80"); continue; }
            Mem.RedirectCall(site, stub); n++;
        }
        Log.Info($"Vídeo: reproductor propio (Media Foundation) en {n} llamadas");
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static int Prepare(nint file, nint dd, nint* stream)
    {
        if (stream != null) *stream = 0;
        try
        {
            string name = Marshal.PtrToStringAnsi(file) ?? "";
            Play(name);
        }
        catch (Exception ex) { Log.Warn("Vídeo: " + ex.Message); }
        finally { EndFrame(); }
        return E_FAIL; // sin stream: el juego no reproduce nada más
    }

    // ---- COM a mano ----
    private static nint Fn(nint obj, int i) => (*(nint**)obj)[i];
    private static void Release(nint obj) { if (obj != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Fn(obj, 2))(obj); }

    private static readonly Guid MT_MAJOR = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MT_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid MT_RATE = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid MT_BITS = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid TYPE_VIDEO = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid TYPE_AUDIO = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid FMT_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid FMT_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid READER_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

    private const uint FirstVideo = 0xFFFFFFFC, FirstAudio = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;

    private static int SetGuid(nint attr, Guid key, Guid v) => ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Fn(attr, 24))(attr, &key, &v);
    private static int SetU32(nint attr, Guid key, uint v) => ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Fn(attr, 21))(attr, &key, v);
    private static int GetU32(nint attr, Guid key, out uint v) { uint x = 0; int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Fn(attr, 7))(attr, &key, &x); v = x; return hr; }
    private static int GetU64(nint attr, Guid key, out ulong v) { ulong x = 0; int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Fn(attr, 8))(attr, &key, &x); v = x; return hr; }

    private static bool StartMf()
    {
        if (_mfReady) return true;
        if (_mfFailed) return false;
        CoInitializeEx(0, 2); // (el juego ya lo ha hecho; da igual el resultado)
        int hr = MFStartup(0x00020070, 0);
        if (hr != 0) { _mfFailed = true; Log.Warn($"Vídeo: MFStartup -> 0x{hr:X8} (¿Windows sin Media Feature Pack?)"); return false; }
        _mfReady = true;
        return true;
    }

    /// <summary>Lector de un solo tipo de flujo (vídeo RGB32 o sonido PCM).</summary>
    private static nint OpenReader(string path, bool video)
    {
        nint attr = 0, reader = 0, type = 0;
        try
        {
            if (MFCreateAttributes(&attr, 1) != 0) return 0;
            if (video) SetU32(attr, READER_VIDEO_PROCESSING, 1);
            int hr = MFCreateSourceReaderFromURL(path, attr, &reader);
            if (hr != 0) { Log.Warn($"Vídeo: abrir {(video ? "imagen" : "sonido")} -> 0x{hr:X8}"); return 0; }
            var sel = (delegate* unmanaged[Stdcall]<nint, uint, int, int>)Fn(reader, 4);
            sel(reader, AllStreams, 0);
            if (sel(reader, video ? FirstVideo : FirstAudio, 1) != 0) { Release(reader); return 0; } // (no hay ese flujo)
            if (MFCreateMediaType(&type) != 0) { Release(reader); return 0; }
            SetGuid(type, MT_MAJOR, video ? TYPE_VIDEO : TYPE_AUDIO);
            SetGuid(type, MT_SUBTYPE, video ? FMT_RGB32 : FMT_PCM);
            if (!video) SetU32(type, MT_BITS, 16);
            hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint*, nint, int>)Fn(reader, 7))(reader, video ? FirstVideo : FirstAudio, null, type);
            if (hr != 0) { Log.Warn($"Vídeo: formato de {(video ? "imagen RGB32" : "sonido PCM")} -> 0x{hr:X8}"); Release(reader); return 0; }
            return reader;
        }
        finally { Release(attr); Release(type); }
    }

    private static nint CurrentType(nint reader, uint stream)
    {
        nint t = 0;
        return ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Fn(reader, 6))(reader, stream, &t) == 0 ? t : 0;
    }

    /// <summary>ReadSample síncrono: devuelve la muestra (o 0) y si ha llegado el final.</summary>
    private static nint Read(nint reader, uint stream, out long time, out bool end)
    {
        uint actual = 0, flags = 0; long ts = 0; nint sample = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Fn(reader, 9))(reader, stream, 0, &actual, &flags, &ts, &sample);
        time = ts;
        end = hr != 0 || (flags & 0x3) != 0; // ERROR | ENDOFSTREAM
        return sample;
    }

    /// <summary>Copia el contenido de una muestra (buffer contiguo) a <paramref name="dst"/> (lo crea si hace falta).</summary>
    private static int CopySample(nint sample, ref byte[] dst)
    {
        nint buf = 0;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Fn(sample, 41))(sample, &buf) != 0 || buf == 0) return 0;
        try
        {
            byte* p = null; uint max = 0, len = 0;
            if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Fn(buf, 3))(buf, &p, &max, &len) != 0) return 0;
            if (dst.Length < len) dst = new byte[len];
            new ReadOnlySpan<byte>(p, (int)len).CopyTo(dst);
            ((delegate* unmanaged[Stdcall]<nint, int>)Fn(buf, 4))(buf);
            return (int)len;
        }
        finally { Release(buf); }
    }

    private static void Play(string name)
    {
        string path = Path.GetFullPath(name);
        if (!File.Exists(path)) { Log.Warn($"Vídeo: no existe {path}"); return; }
        var be = Backend.Current;
        if (be == null || !be.Ready) { Log.Warn("Vídeo: el motor aún no está listo; se salta " + name); return; }
        if (!StartMf()) return;

        nint vr = OpenReader(path, true), ar = OpenReader(path, false);
        nint wave = 0;
        var headers = new System.Collections.Generic.List<nint>();
        try
        {
            if (vr == 0) { Log.Warn($"Vídeo: no se puede decodificar {name}; se salta"); return; }
            // medidas y orden de las filas
            nint vt = CurrentType(vr, FirstVideo);
            GetU64(vt, MT_FRAME_SIZE, out ulong fs);
            int vw = (int)(fs >> 32), vh = (int)(fs & 0xFFFFFFFF);
            int stride = GetU32(vt, MT_DEFAULT_STRIDE, out uint st) == 0 ? (int)st : vw * 4;
            Release(vt);
            if (vw <= 0 || vh <= 0 || vw > 4096 || vh > 4096) { Log.Warn($"Vídeo: medidas raras {vw}x{vh}"); return; }

            // sonido
            int rate = 0, ch = 0, blockBytes = 0;
            if (ar != 0)
            {
                nint at = CurrentType(ar, FirstAudio);
                GetU32(at, MT_RATE, out uint r); GetU32(at, MT_CHANNELS, out uint c);
                Release(at);
                rate = (int)r; ch = (int)c; blockBytes = ch * 2;
                if (rate > 0 && ch > 0)
                {
                    byte* wf = stackalloc byte[20];
                    *(ushort*)wf = 1; *(ushort*)(wf + 2) = (ushort)ch; *(uint*)(wf + 4) = (uint)rate;
                    *(uint*)(wf + 8) = (uint)(rate * blockBytes); *(ushort*)(wf + 12) = (ushort)blockBytes; *(ushort*)(wf + 14) = 16; *(ushort*)(wf + 16) = 0;
                    nint h = 0;
                    int mr = waveOutOpen(&h, 0xFFFFFFFF, wf, 0, 0, 0);
                    if (mr == 0) { wave = h; waveOutPause(wave); }
                    else Log.Warn($"Vídeo: waveOutOpen -> {mr}; sin sonido");
                }
                if (wave == 0) { Release(ar); ar = 0; }
            }
            Log.Info($"Vídeo: {name}: {vw}x{vh} (paso {stride}){(wave != 0 ? $", sonido {rate} Hz x{ch}" : ", sin sonido")}");

            _vw = vw; _vh = vh;
            uint black = 0xFF000000;
            if (_blackTex == 0) _blackTex = be.CreateRgbaTexture(1, 1, &black);
            _active = true;
            be.Present(false); // pantalla en negro mientras llega el primer fotograma

            long qf, q0, qn; QueryPerformanceFrequency(&qf);
            byte[] vbuf = Array.Empty<byte>(), abuf = Array.Empty<byte>();
            uint[] pix = new uint[vw * vh];
            bool vEnd = false, aEnd = ar == 0, started = false, armed = false, skipped = false;
            nint pending = 0; long pendingTime = 0;
            long audioBytes = 0; // bytes escritos
            int frames = 0;
            nint* msg = stackalloc nint[8];
            uint* mmt = stackalloc uint[3];
            QueryPerformanceCounter(&q0);

            while (true)
            {
                // mensajes: la entrada se descarta (como el juego), el resto se atiende para que la ventana responda
                while (PeekMessageW(msg, 0, 0, 0, 1) != 0)
                {
                    uint m = (uint)msg[1];
                    if (m == 0x12) { PostQuitMessage((int)msg[2]); skipped = true; break; } // WM_QUIT
                    if ((m >= 0x100 && m <= 0x109) || (m >= 0x200 && m <= 0x20E)) continue;
                    TranslateMessage(msg); DispatchMessageW(msg);
                }
                // saltar: Esc, espacio o clic (tras haberlos soltado todos una vez)
                bool down = (GetAsyncKeyState(0x1B) & 0x8000) != 0 || (GetAsyncKeyState(0x20) & 0x8000) != 0
                         || (GetAsyncKeyState(1) & 0x8000) != 0 || (GetAsyncKeyState(2) & 0x8000) != 0;
                bool fg = GetForegroundWindow() == Display.Hwnd || Display.Hwnd == 0;
                if (!down) armed = true;
                else if (armed && fg) skipped = true;
                if (skipped) break;

                // sonido: mantener ~0,5 s en cola
                for (int i = headers.Count - 1; i >= 0; i--)
                {
                    nint hd = headers[i];
                    if ((*(uint*)(hd + 16) & 1) == 0) continue; // WHDR_DONE
                    waveOutUnprepareHeader(wave, hd, 32);
                    NativeMemory.Free((void*)*(nint*)hd);
                    NativeMemory.Free((void*)hd);
                    headers.RemoveAt(i);
                }
                while (!aEnd && headers.Count < 16)
                {
                    nint s = Read(ar, FirstAudio, out _, out bool e);
                    if (s != 0)
                    {
                        int len = CopySample(s, ref abuf);
                        Release(s);
                        if (len > 0)
                        {
                            nint hd = (nint)NativeMemory.AllocZeroed(32);
                            nint data = (nint)NativeMemory.Alloc((nuint)len);
                            fixed (byte* src = abuf) Buffer.MemoryCopy(src, (void*)data, len, len);
                            *(nint*)hd = data; *(uint*)(hd + 4) = (uint)len;
                            if (waveOutPrepareHeader(wave, hd, 32) == 0 && waveOutWrite(wave, hd, 32) == 0) { headers.Add(hd); audioBytes += len; }
                            else { NativeMemory.Free((void*)data); NativeMemory.Free((void*)hd); }
                        }
                    }
                    if (e) aEnd = true;
                    if (s == 0 && !e) break;
                }
                if (!started)
                {
                    started = true;
                    if (wave != 0) waveOutRestart(wave);
                    QueryPerformanceCounter(&q0);
                }

                // reloj (100 ns): el sonido que ya ha sonado o, sin sonido, el tiempo transcurrido
                long now;
                if (wave != 0)
                {
                    mmt[0] = 4; mmt[1] = 0; mmt[2] = 0; // TIME_BYTES
                    waveOutGetPosition(wave, mmt, 12);
                    now = (long)mmt[1] * 10_000_000L / Math.Max(1, rate * blockBytes);
                    if (aEnd && headers.Count == 0) { QueryPerformanceCounter(&qn); now = Math.Max(now, (qn - q0) * 10_000_000L / qf); }
                }
                else { QueryPerformanceCounter(&qn); now = (qn - q0) * 10_000_000L / qf; }

                // imagen
                if (pending == 0 && !vEnd)
                {
                    pending = Read(vr, FirstVideo, out pendingTime, out bool e);
                    if (e) vEnd = true;
                }
                if (pending != 0 && pendingTime <= now)
                {
                    int len = CopySample(pending, ref vbuf);
                    Release(pending); pending = 0;
                    int abs = Math.Abs(stride);
                    if (len >= abs * vh && abs >= vw * 4)
                    {
                        fixed (byte* src = vbuf)
                        fixed (uint* dst = pix)
                            for (int y = 0; y < vh; y++)
                            {
                                uint* s = (uint*)(src + (stride < 0 ? (vh - 1 - y) : y) * abs), d = dst + y * vw;
                                for (int x = 0; x < vw; x++) d[x] = s[x] | 0xFF000000;
                            }
                        fixed (uint* p = pix)
                        {
                            nint tex = be.CreateRgbaTexture(vw, vh, p);
                            if (tex != 0) { Layer.ReleaseCom(_frameTex); _frameTex = tex; }
                        }
                        be.Present(false);
                        frames++;
                    }
                    continue;
                }
                if (vEnd && pending == 0 && (wave == 0 || (aEnd && headers.Count == 0))) break;
                System.Threading.Thread.Sleep(1);
            }
            Log.Info($"Vídeo: {name}: {frames} fotogramas{(skipped ? " (saltado)" : "")}");

            // como el juego: esperar a soltar la tecla y descartar la entrada pendiente
            for (int i = 0; i < 2000 && ((GetAsyncKeyState(0x1B) & 0x8000) != 0 || (GetAsyncKeyState(0x20) & 0x8000) != 0); i++)
                System.Threading.Thread.Sleep(1);
            System.Threading.Thread.Sleep(100);
            while (PeekMessageW(msg, 0, 0x100, 0x109, 1) != 0) { }
            while (PeekMessageW(msg, 0, 0x200, 0x20E, 1) != 0) { }
        }
        finally
        {
            if (wave != 0)
            {
                waveOutReset(wave);
                foreach (nint hd in headers)
                {
                    waveOutUnprepareHeader(wave, hd, 32);
                    NativeMemory.Free((void*)*(nint*)hd);
                    NativeMemory.Free((void*)hd);
                }
                waveOutClose(wave);
            }
            Release(vr); Release(ar);
        }
    }

    private static void EndFrame()
    {
        _active = false;
        Layer.ReleaseCom(_frameTex); _frameTex = 0;
    }

    /// <summary>Al presentar (los dos motores): fondo negro y el fotograma, ajustado al área de la imagen.</summary>
    public static void Draw()
    {
        if (!_active) return;
        var be = Backend.Current;
        var (aw, ah) = be.OverlayArea;
        if (aw <= 0 || ah <= 0) return;
        float* q = stackalloc float[28];
        void Quad(float x0, float y0, float x1, float y1)
        {
            float[] xs = { x0, x1, x0, x1 }, ys = { y0, y0, y1, y1 }, us = { 0, 1, 0, 1 }, vs = { 0, 0, 1, 1 };
            for (int i = 0; i < 4; i++)
            {
                float* p = q + i * 7;
                p[0] = xs[i] - 0.5f; p[1] = ys[i] - 0.5f; p[2] = 0; p[3] = 1; *(uint*)(p + 4) = 0xFFFFFFFF; p[5] = us[i]; p[6] = vs[i];
            }
        }
        if (_blackTex != 0) { Quad(0, 0, aw, ah); be.DrawOverlay(_blackTex, q, 1); }
        if (_frameTex != 0 && _vw > 0 && _vh > 0)
        {
            float k = MathF.Min(aw / (float)_vw, ah / (float)_vh);
            float w = _vw * k, h = _vh * k, x = (aw - w) / 2, y = (ah - h) / 2;
            Quad(x, y, x + w, y + h); be.DrawOverlay(_frameTex, q, 1);
        }
    }
}
