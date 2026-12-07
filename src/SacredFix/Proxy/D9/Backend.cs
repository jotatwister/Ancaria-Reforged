using System;

namespace SacredFix.Proxy.D9;

/// <summary>
/// Motor de dibujo de la capa: lo que necesita la parte común (DirectDraw7, Surface7, Device7, Overlay), que entiende a
/// DirectX 7, para dibujar con una API concreta. Todo se expresa con la semántica de DirectX 7: números de estado de
/// render y de etapa de textura de D3D7, matrices D3D7 (WORLD = 1), FVF de D3D7, formatos D3DFORMAT. Cada motor
/// traduce a lo suyo. Hoy solo hay uno: Backend9 (Direct3D 9).
/// </summary>
internal abstract unsafe class Backend
{
    /// <summary>
    /// Cerrojo del motor: el juego llama desde varios hilos (presentar, dibujar y cargar texturas) y el contexto de D3D11
    /// (y el estado propio de cada motor) no admite dos llamadas a la vez; sin él, cierres al azar dentro del driver.
    /// Cada entrada pública lo toma (reentrante) y llama a su implementación (...Impl).
    /// </summary>
    public static readonly object Gate = new();

    public static Backend Current = null!; // lo elige Layer.Init según [Display] Renderer

    /// <summary>Tras perder y recuperar el dispositivo: la parte común vuelve a poner sus estados.</summary>
    public static event Action? AfterReset;
    protected static void RaiseAfterReset() => AfterReset?.Invoke();

    // ---- dispositivo ----
    public bool Create() { lock (Gate) return CreateImpl(); }
    protected abstract bool CreateImpl();        // con los datos de Display; idempotente
    public abstract bool Ready { get; }
    public void Evict() { lock (Gate) EvictImpl(); }
    protected abstract void EvictImpl();

    // ---- superficies (Surface7 guarda los recursos del motor en Tex / Surf) ----
    public bool CreateTexture(Surface7 s) { lock (Gate) return CreateTextureImpl(s); }
    protected abstract bool CreateTextureImpl(Surface7 s);   // textura gestionada de un nivel con el formato s.Fmt
    public bool CreateSysMem(Surface7 s) { lock (Gate) return CreateSysMemImpl(s); }
    protected abstract bool CreateSysMemImpl(Surface7 s);    // superficie fuera de pantalla en memoria del sistema
    public void Release(Surface7 s) { lock (Gate) ReleaseImpl(s); }
    protected abstract void ReleaseImpl(Surface7 s);
    public bool Lock(Surface7 s, int* rect, uint flags, out byte* bits, out int pitch) { lock (Gate) return LockImpl(s, rect, flags, out bits, out pitch); }
    protected abstract bool LockImpl(Surface7 s, int* rect, uint flags, out byte* bits, out int pitch);
    public void Unlock(Surface7 s) { lock (Gate) UnlockImpl(s); }
    protected abstract void UnlockImpl(Surface7 s);
    public int GetDC(Surface7 s, nint* dc) { lock (Gate) return GetDCImpl(s, dc); }
    protected abstract int GetDCImpl(Surface7 s, nint* dc);
    public int ReleaseDC(Surface7 s, nint dc) { lock (Gate) return ReleaseDCImpl(s, dc); }
    protected abstract int ReleaseDCImpl(Surface7 s, nint dc);
    /// <summary>Relleno de color de la pantalla del juego (primaria / back buffer).</summary>
    public int FillScreen(int* rect, uint color) { lock (Gate) return FillScreenImpl(rect, color); }
    protected abstract int FillScreenImpl(int* rect, uint color);
    /// <summary>Presenta lo dibujado. gameFrame = fotograma normal del juego (Flip); false = tras GDI o Lock.</summary>
    public void Present(bool gameFrame) { lock (Gate) PresentImpl(gameFrame); }
    protected abstract void PresentImpl(bool gameFrame);

    // ---- dispositivo 3D (semántica D3D7) ----
    public bool BeginFrame() { lock (Gate) return BeginFrameImpl(); }
    protected abstract bool BeginFrameImpl();    // recupera el dispositivo si hace falta
    public int BeginScene() { lock (Gate) return BeginSceneImpl(); }
    protected abstract int BeginSceneImpl();
    public int EndScene() { lock (Gate) return EndSceneImpl(); }
    protected abstract int EndSceneImpl();
    public int Clear(uint count, nint rects, uint flags, uint color, float z, uint stencil) { lock (Gate) return ClearImpl(count, rects, flags, color, z, stencil); }
    protected abstract int ClearImpl(uint count, nint rects, uint flags, uint color, float z, uint stencil);
    public uint DefaultRenderState(int s) { lock (Gate) return DefaultRenderStateImpl(s); }
    protected abstract uint DefaultRenderStateImpl(int s);
    public uint DefaultTextureStageState(uint stage, int t) { lock (Gate) return DefaultTextureStageStateImpl(stage, t); }
    protected abstract uint DefaultTextureStageStateImpl(uint stage, int t);
    public int SetRenderState(int s, uint v) { lock (Gate) return SetRenderStateImpl(s, v); }
    protected abstract int SetRenderStateImpl(int s, uint v);
    public int SetTextureStageState(uint stage, int t, uint v) { lock (Gate) return SetTextureStageStateImpl(stage, t, v); }
    protected abstract int SetTextureStageStateImpl(uint stage, int t, uint v);
    public int SetTransform(int s, float* m) { lock (Gate) return SetTransformImpl(s, m); }
    protected abstract int SetTransformImpl(int s, float* m);
    public int GetTransform(int s, float* m) { lock (Gate) return GetTransformImpl(s, m); }
    protected abstract int GetTransformImpl(int s, float* m);
    public int MultiplyTransform(int s, float* m) { lock (Gate) return MultiplyTransformImpl(s, m); }
    protected abstract int MultiplyTransformImpl(int s, float* m);
    public int SetViewport(nint vp) { lock (Gate) return SetViewportImpl(vp); }
    protected abstract int SetViewportImpl(nint vp);
    public int GetViewport(nint vp) { lock (Gate) return GetViewportImpl(vp); }
    protected abstract int GetViewportImpl(nint vp);
    public int SetMaterial(nint m) { lock (Gate) return SetMaterialImpl(m); }
    protected abstract int SetMaterialImpl(nint m);
    public int GetMaterial(nint m) { lock (Gate) return GetMaterialImpl(m); }
    protected abstract int GetMaterialImpl(nint m);
    public int SetLight(uint i, nint l) { lock (Gate) return SetLightImpl(i, l); }
    protected abstract int SetLightImpl(uint i, nint l);
    public int GetLight(uint i, nint l) { lock (Gate) return GetLightImpl(i, l); }
    protected abstract int GetLightImpl(uint i, nint l);
    public int LightEnable(uint i, int on) { lock (Gate) return LightEnableImpl(i, on); }
    protected abstract int LightEnableImpl(uint i, int on);
    public int GetLightEnable(uint i, int* on) { lock (Gate) return GetLightEnableImpl(i, on); }
    protected abstract int GetLightEnableImpl(uint i, int* on);
    public int SetTexture(uint stage, Surface7? s) { lock (Gate) return SetTextureImpl(stage, s); }
    protected abstract int SetTextureImpl(uint stage, Surface7? s);
    public int Draw(int type, uint fvf, nint verts, uint vcount, int stride) { lock (Gate) return DrawImpl(type, fvf, verts, vcount, stride); }
    protected abstract int DrawImpl(int type, uint fvf, nint verts, uint vcount, int stride);
    public int DrawIndexed(int type, uint fvf, nint verts, uint vcount, ushort* idx, uint icount, int stride) { lock (Gate) return DrawIndexedImpl(type, fvf, verts, vcount, idx, icount, stride); }
    protected abstract int DrawIndexedImpl(int type, uint fvf, nint verts, uint vcount, ushort* idx, uint icount, int stride);

    // ---- superposición (contador de FPS, segundos de recarga) ----
    public nint CreateRgbaTexture(int w, int h, uint* pixels) { lock (Gate) return CreateRgbaTextureImpl(w, h, pixels); }
    protected abstract nint CreateRgbaTextureImpl(int w, int h, uint* pixels);

    // ---- atlas «sombra» de las letras del juego (solo D3D11 con imagen interna ampliada) ----
    public virtual bool ShadowsOn => false;
    /// <summary>El juego ha copiado una letra a su atlas: (dx, dy, w, h) en el atlas; (ox, oy) origen del texto en el atlas.</summary>
    public void FontGlyph(Surface7 atlas, int dx, int dy, int w, int h, char ch, nint font, int ox, int oy, bool known) { lock (Gate) FontGlyphImpl(atlas, dx, dy, w, h, ch, font, ox, oy, known); }
    protected virtual void FontGlyphImpl(Surface7 atlas, int dx, int dy, int w, int h, char ch, nint font, int ox, int oy, bool known) { }
    /// <summary>Cuadrados texturizados sobre la imagen final, en píxeles de pantalla: 4 vértices por cuadrado (tira),
    /// 7 floats cada uno (x, y, z, rhw, color, u, v).</summary>
    public void DrawOverlay(nint tex, float* verts, int quads) { lock (Gate) DrawOverlayImpl(tex, verts, quads); }
    protected abstract void DrawOverlayImpl(nint tex, float* verts, int quads);
    /// <summary>Lo mismo, pero dentro de la imagen del juego (antes de que el juego pinte su cursor), en píxeles de
    /// SceneSize. false si el motor no sabe hacerlo (entonces se dibuja al presentar).</summary>
    public bool DrawOverlayInScene(nint tex, float* verts, int quads) { lock (Gate) return DrawOverlayInSceneImpl(tex, verts, quads); }
    protected virtual bool DrawOverlayInSceneImpl(nint tex, float* verts, int quads) => false;
    public virtual (int w, int h) SceneSize => (0, 0);
    /// <summary>Área (en píxeles de DrawOverlay) que ocupa la imagen del juego al presentar.</summary>
    public virtual (int w, int h) OverlayArea => (Display.Width, Display.Height);
}
