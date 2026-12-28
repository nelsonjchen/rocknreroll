// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;

// Asset types. Each keeps the data the game reads and a Godot resource
// handle that the host fills when the asset is imported.
namespace UnityEngine
{
    public enum TextureFormat { Alpha8 = 1, ARGB4444 = 2, RGB24 = 3, RGBA32 = 4, ARGB32 = 5, RGB565 = 7, DXT1 = 10, DXT5 = 12, BGRA32 = 14, RGBAHalf = 17, RGBAFloat = 20 }
    public enum RenderTextureFormat { ARGB32 = 0, Depth = 1, ARGBHalf = 2, Shadowmap = 3, RGB565 = 4, ARGB4444 = 5, ARGB1555 = 6, Default = 7, ARGBFloat = 11, R8 = 16, DefaultHDR = 9 }
    public enum RenderTextureReadWrite { Default, Linear, sRGB }
    public enum FilterMode { Point, Bilinear, Trilinear }
    public enum TextureWrapMode { Repeat, Clamp, Mirror, MirrorOnce }
    public enum SpriteMeshType { FullRect, Tight }

    /// A file that couldn't be read (REROLL's drive went away for a moment) is read again when it is next needed,
    /// but not for a second: meanwhile what it holds is empty, not an error in every frame.
    struct ReadAgain
    {
        [NonSerialized] long at;
        internal readonly bool Now => at == 0 || Environment.TickCount64 >= at;
        internal readonly bool Tried => at != 0;
        internal void Failed() => at = Environment.TickCount64 + 1000;

        // A level has thousands of models: with REROLL's whole folder gone they must not each fail every second. One look
        // a second, on another thread, tells when it is back.
        static volatile bool folderGone;
        static long lookAgain;
        internal static void Folder()
        {
            if (!folderGone && Application.DataRoot != "" && !System.IO.Directory.Exists(Application.DataRoot)) (lookAgain, folderGone) = (Environment.TickCount64 + 1000, true);
        }
        internal static bool FolderGone
        {
            get
            {
                if (folderGone && Environment.TickCount64 >= lookAgain)
                {
                    lookAgain = Environment.TickCount64 + 1000;
                    System.Threading.Tasks.Task.Run(() => folderGone = !System.IO.Directory.Exists(Application.DataRoot));
                }
                return folderGone;
            }
        }
    }

    public class Texture : Object
    {
        [NonSerialized] Godot.Texture2D godotTextureValue;
        /// The Godot resource behind this texture. Replacing it bumps GodotEpoch,
        /// so the host can recheck materials that sample it (DrawSchedule).
        public Godot.Texture2D godotTexture
        {
            get
            {
                if (makeLater is { } make && again.Now)
                {
                    makeLater = null;
                    try { godotTextureValue = make(); }
                    // An exception here would leave out all that its canvas draws after it.
                    catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException)
                    {
                        if (!again.Tried) Debug.LogWarning($"Picture {name} could not be read: {e.Message}");
                        makeLater = make; again.Failed();
                        return godotTextureValue;
                    }
                    catch { makeLater = make; again.Failed(); throw; }
                    if (again.Tried) GodotEpoch++;
                }
                return godotTextureValue;
            }
            set { makeLater = null; if (ReferenceEquals(godotTextureValue, value)) return; godotTextureValue = value; GodotEpoch++; }
        }
        /// Makes the picture when it is first asked for: most of the controller pictures never are.
        [NonSerialized] internal Func<Godot.Texture2D> makeLater;
        [NonSerialized] ReadAgain again;
        internal static int GodotEpoch;
        protected int widthValue, heightValue;

        public virtual int width { get => widthValue; set => widthValue = value; }
        public virtual int height { get => heightValue; set => heightValue = value; }
        public FilterMode filterMode { get; set; } = FilterMode.Bilinear;
        public TextureWrapMode wrapMode { get; set; }
        public int anisoLevel { get; set; } = 1;
        public float mipMapBias { get; set; }
        public Vector2 texelSize => new Vector2(width > 0 ? 1f / width : 0f, height > 0 ? 1f / height : 0f);
    }

    public sealed class Texture2D : Texture
    {
        [NonSerialized] Godot.Image image;
        [NonSerialized] bool readbackBottomFirst;
        /// Smaller copies the host draws when this finished picture is shown
        /// well below its size; null for a texture a script may still change.
        [NonSerialized] internal KatamariReroll.Host.Render.ReducedArt Reduced;
        /// A TextMesh Pro atlas whose distances are in the red channel, not in alpha (TextureLoader).
        [NonSerialized] internal bool FieldInRed;
        /// A file a script read into a texture made with mipmaps (the album's photos): REROLL draws it averaged where
        /// it is much smaller than it is, and so does NativeCanvas, which needs no mipmaps for that.
        [NonSerialized] internal bool Averaged;
        readonly bool mipmaps;

        public Texture2D(int width, int height) : this(width, height, TextureFormat.RGBA32, true) { }

        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipmap)
        {
            widthValue = width;
            heightValue = height;
            format = textureFormat;
            mipmaps = mipmap;
            image = Godot.Image.CreateEmpty(Math.Max(1, width), Math.Max(1, height), false, Godot.Image.Format.Rgba8);
        }

        public Texture2D(int width, int height, TextureFormat textureFormat, bool mipmap, bool linear) : this(width, height, textureFormat, mipmap) { }

        internal Texture2D() { }

        internal Texture2D WithSize(int width, int height)
        {
            widthValue = width;
            heightValue = height;
            return this;
        }

        internal static Texture2D FromGodot(string name, Godot.Texture2D texture) => new()
        {
            name = name,
            godotTexture = texture,
            widthValue = texture?.GetWidth() ?? 0,
            heightValue = texture?.GetHeight() ?? 0,
        };

        public TextureFormat format { get; private set; } = TextureFormat.RGBA32;
        public static Texture2D whiteTexture { get; } = Solid("UnityWhite", Color.white);
        public static Texture2D blackTexture { get; } = Solid("UnityBlack", Color.black);

        static Texture2D Solid(string name, Color color)
        {
            var t = new Texture2D(4, 4) { name = name };
            var pixels = new Color[16];
            for (var i = 0; i < 16; i++) pixels[i] = color;
            t.SetPixels(pixels);
            t.Apply();
            return t;
        }

        Godot.Image Editable()
        {
            if (image == null)
            {
                image = godotTexture?.GetImage() ?? Godot.Image.CreateEmpty(Math.Max(1, width), Math.Max(1, height), false, Godot.Image.Format.Rgba8);
                if (image.IsCompressed()) image.Decompress();
                image.Convert(Godot.Image.Format.Rgba8);
                if (readbackBottomFirst) image.FlipY();
            }
            return image;
        }

        // Unity's pixel origin is bottom-left; Godot images are top-left.
        public Color GetPixel(int x, int y)
        {
            var img = Editable();
            var c = img.GetPixel(Mathf.Clamp(x, 0, img.GetWidth() - 1), Mathf.Clamp(img.GetHeight() - 1 - y, 0, img.GetHeight() - 1));
            return new Color(c.R, c.G, c.B, c.A);
        }

        public void SetPixel(int x, int y, Color color)
        {
            var img = Editable();
            if (x < 0 || y < 0 || x >= img.GetWidth() || y >= img.GetHeight()) return;
            img.SetPixel(x, img.GetHeight() - 1 - y, new Godot.Color(color.r, color.g, color.b, color.a));
        }

        // A whole block is copied out and in once: a call into Godot for every
        // pixel held the game for 80 ms at each press of the Prince's camera.
        // The two conversions are Image.GetPixel's and SetPixel's for Rgba8 (4.8 rounds, 4.7 cut off).
        static Color Unpack(byte[] data, int at) => new Color(data[at] / 255f, data[at + 1] / 255f, data[at + 2] / 255f, data[at + 3] / 255f);
        static byte Pack(float value) => (byte)Math.Clamp(MathF.Round(value * 255f, MidpointRounding.AwayFromZero), 0, 255);

        public Color[] GetPixels() => GetPixels(0, 0, Editable().GetWidth(), Editable().GetHeight());

        public Color[] GetPixels(int x, int y, int blockWidth, int blockHeight)
        {
            var pixels = new Color[blockWidth * blockHeight];
            var img = Editable();
            int w = img.GetWidth(), h = img.GetHeight();
            var data = img.GetData();
            for (var j = 0; j < blockHeight; j++)
            {
                int row = (h - 1 - Math.Clamp(y + j, 0, h - 1)) * w;
                for (var i = 0; i < blockWidth; i++)
                    pixels[j * blockWidth + i] = Unpack(data, (row + Math.Clamp(x + i, 0, w - 1)) * 4);
            }
            return pixels;
        }

        public void SetPixels(int x, int y, int blockWidth, int blockHeight, Color[] colors)
        {
            var img = Editable();
            int w = img.GetWidth(), h = img.GetHeight();
            var data = img.GetData();
            for (var j = Math.Max(0, -y); j < blockHeight && y + j < h; j++)
            for (var i = Math.Max(0, -x); i < blockWidth && x + i < w && j * blockWidth + i < colors.Length; i++)
            {
                var color = colors[j * blockWidth + i];
                int at = ((h - 1 - y - j) * w + x + i) * 4;
                data[at] = Pack(color.r); data[at + 1] = Pack(color.g); data[at + 2] = Pack(color.b); data[at + 3] = Pack(color.a);
            }
            img.SetData(w, h, img.HasMipmaps(), img.GetFormat(), data);
        }

        public void SetPixels(Color[] colors) => SetPixels(0, 0, Editable().GetWidth(), Editable().GetHeight(), colors);

        public Color32[] GetPixels32()
        {
            var source = GetPixels();
            var pixels = new Color32[source.Length];
            for (var i = 0; i < source.Length; i++) pixels[i] = source[i];
            return pixels;
        }

        public void SetPixels32(Color32[] colors)
        {
            var converted = new Color[colors.Length];
            for (var i = 0; i < colors.Length; i++) converted[i] = colors[i];
            SetPixels(converted);
        }

        // Retain the GPU copy until a script actually asks for CPU pixels.
        internal static Texture2D Capture(RenderTexture source, int width, int height)
        {
            if (RenderHost.Current is KatamariReroll.Host.Render.NativeRenderHost renderer &&
                renderer.CapturePhoto(source, width, height) is {} photo)
                return new Texture2D { widthValue = width, heightValue = height, godotTexture = photo, readbackBottomFirst = true };
            var captured = source?.CaptureImage();
            if (captured == null || captured.IsEmpty())
            {
                captured?.Dispose();
                captured = Godot.Image.CreateEmpty(width, height, false, Godot.Image.Format.Rgba8);
            }
            else
            {
                captured.Convert(Godot.Image.Format.Rgba8);
                if (captured.GetWidth() != width || captured.GetHeight() != height)
                    captured.Resize(width, height, source.filterMode == FilterMode.Point
                        ? Godot.Image.Interpolation.Nearest : Godot.Image.Interpolation.Bilinear);
            }
            var result = new Texture2D { widthValue = width, heightValue = height, image = captured };
            result.ApplyBottomRowFirst();
            return result;
        }

        public void ReadPixels(Rect source, int destX, int destY) => ReadPixels(source, destX, destY, true);

        public void ReadPixels(Rect source, int destX, int destY, bool recalculateMipMaps)
        {
            using var from = RenderTexture.active?.CaptureImage() ?? Graphics.CaptureScreen();
            if (from == null) return;
            var img = Editable();
            var region = new Godot.Rect2I((int)source.x, from.GetHeight() - (int)source.yMax, (int)source.width, (int)source.height);
            img.BlitRect(from, region, new Godot.Vector2I(destX, img.GetHeight() - destY - (int)source.height));
        }

        public void Apply() => Apply(true, false);
        public void Apply(bool updateMipmaps) => Apply(updateMipmaps, false);

        public void Apply(bool updateMipmaps, bool makeNoLongerReadable)
        {
            ApplyBottomRowFirst();
        }

        // Unity UVs sample bottom-first rows, as with imported textures. Keep
        // the editable image in Godot row order for pixel operations and encoding.
        internal void ApplyBottomRowFirst()
        {
            Reduced = null;
            using var upload = BottomRowFirst();
            Upload(upload);
        }

        internal Godot.Image BottomRowFirst()
        {
            var copy = (Godot.Image)Editable().Duplicate();
            copy.FlipY();
            return copy;
        }

        void Upload(Godot.Image img)
        {
            if (godotTexture is Godot.ImageTexture existing && existing.GetWidth() == img.GetWidth() && existing.GetHeight() == img.GetHeight()
                && KatamariReroll.Data.SharedTextures.Claim(existing)) // else another picture shows it too
                existing.Update(img);
            else godotTexture = Godot.ImageTexture.CreateFromImage(img);
        }

        public bool Resize(int width, int height)
        {
            widthValue = width;
            heightValue = height;
            image = Godot.Image.CreateEmpty(Math.Max(1, width), Math.Max(1, height), false, Godot.Image.Format.Rgba8);
            return true;
        }

        public byte[] EncodeToPNG() => Editable().SavePngToBuffer();
        public byte[] EncodeToJPG() => EncodeToJPG(75);
        public byte[] EncodeToJPG(int quality) => Editable().SaveJpgToBuffer(quality / 100f);

        public bool LoadImage(byte[] data)
        {
            Averaged = mipmaps;
            return LoadImage(data, alreadyBottomRowFirst: false);
        }

        internal bool LoadImage(byte[] data, bool alreadyBottomRowFirst)
        {
            var img = new Godot.Image();
            bool jpg = data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8; // the photo album: a failed PNG try logs errors
            if ((jpg ? img.LoadJpgFromBuffer(data) : img.LoadPngFromBuffer(data)) != Godot.Error.Ok) return false;
            if (alreadyBottomRowFirst) { img.Convert(Godot.Image.Format.Rgba8); img.FlipY(); }
            LoadImage(img);
            return true;
        }

        /// Port: LoadImage for pixels already decoded (Godot row order), without a PNG round trip.
        internal void LoadImage(Godot.Image img)
        {
            img.Convert(Godot.Image.Format.Rgba8);
            image = img;
            widthValue = img.GetWidth();
            heightValue = img.GetHeight();
            Apply();
        }
    }

    public sealed class RenderTexture : Texture
    {
        [NonSerialized] internal Godot.SubViewport viewport;
        [NonSerialized] internal Godot.Image blitImage;
        [NonSerialized] internal Godot.ImageTexture blitTexture;
        /// Host bookkeeping for skipping unseen targets (Host/Render/TargetSkip):
        /// the last frame a canvas drew this texture, and whether anything other
        /// than a canvas ever read it (a material, a particle, a blit or a script).
        [NonSerialized] internal ulong hostCanvasFrame = ulong.MaxValue;
        [NonSerialized] internal bool hostOtherUse;
        /// The viewport of this target that is rendered before the pages that show it (NativeRenderHost.RenderBeforePages).
        [NonSerialized] internal object hostShownFirst;
        /// The frame of this target's last camera-image blit, and whether that
        /// copy was skipped (unseen, TargetSkip).
        [NonSerialized] internal ulong hostBlitFrame = ulong.MaxValue;
        [NonSerialized] internal bool hostBlitSkipped;
        public static RenderTexture active { get; set; }

        public RenderTexture(int width, int height, int depth)
        {
            widthValue = width;
            heightValue = height;
            this.depth = depth;
        }

        public RenderTexture(int width, int height, int depth, RenderTextureFormat format) : this(width, height, depth) { this.format = format; }

        public RenderTexture(int width, int height, int depth, RenderTextureFormat format, RenderTextureReadWrite readWrite) : this(width, height, depth, format) { }

        public int depth { get; set; }
        public RenderTextureFormat format { get; set; }
        public bool useMipMap { get; set; }
        public bool autoGenerateMips { get; set; }
        public int antiAliasing { get; set; } = 1;
        public bool isPowerOfTwo { get; set; }
        public bool useDynamicScale { get; set; }
        public RenderBuffer colorBuffer => new() { texture = this };
        public RenderBuffer depthBuffer => new() { texture = this, depth = true };
        public void MarkRestoreExpected() { }

        public bool Create() => RenderHost.Current?.CreateRenderTexture(this) ?? false;
        public bool IsCreated() => viewport != null;
        public void Release() => RenderHost.Current?.ReleaseRenderTexture(this);
        internal override void DestroyNow()
        {
            Release();
            base.DestroyNow();
        }
        public void DiscardContents() { }

        public static RenderTexture GetTemporary(int width, int height, int depthBuffer = 0, RenderTextureFormat format = RenderTextureFormat.Default) =>
            new RenderTexture(width, height, depthBuffer, format);

        public static void ReleaseTemporary(RenderTexture temp) => temp?.Release();

        internal Godot.Image CaptureImage() => (hostOtherUse = true) && blitImage != null
            ? (Godot.Image)blitImage.Duplicate() : KatamariReroll.Host.Render.ViewportImage.Read(viewport);
    }

    public sealed class Sprite : Object
    {
        public Texture2D texture { get; internal set; }
        public Rect rect { get; internal set; }
        public Rect textureRect { get; internal set; }
        public Vector2 textureRectOffset { get; internal set; }
        public Vector2 pivot { get; internal set; }
        public float pixelsPerUnit { get; internal set; } = 100f;
        public Vector4 border { get; internal set; }
        public Bounds bounds { get; internal set; }

        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot) => Create(texture, rect, pivot, 100f);

        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit) => new()
        {
            texture = texture,
            rect = rect,
            textureRect = rect,
            pivot = new Vector2(pivot.x * rect.width, pivot.y * rect.height),
            pixelsPerUnit = pixelsPerUnit,
            name = texture?.name ?? "Sprite",
        };

        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType) =>
            Create(texture, rect, pivot, pixelsPerUnit);

        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType, Vector4 border)
        {
            var sprite = Create(texture, rect, pivot, pixelsPerUnit);
            sprite.border = border;
            return sprite;
        }
    }

    public sealed class Shader : Object
    {
        static readonly Dictionary<string, int> propertyIds = new();
        static readonly Dictionary<string, Shader> byName = new();
        internal static readonly Dictionary<int, object> globals = new();

        public static Shader Find(string name)
        {
            if (!byName.TryGetValue(name, out var shader)) byName[name] = shader = new Shader { name = name };
            return shader;
        }

        public static int PropertyToID(string name)
        {
            if (!propertyIds.TryGetValue(name, out var id)) propertyIds[name] = id = propertyIds.Count + 1;
            return id;
        }

        internal static string NameOf(int id)
        {
            foreach (var pair in propertyIds) if (pair.Value == id) return pair.Key;
            return null;
        }

        public bool isSupported => true;
        public int maximumLOD { get; set; }
        public static int globalMaximumLOD { get; set; }

        /// Bumped whenever a global's value actually changes (games often re-set
        /// the same light vectors every frame), so materials can skip republishing.
        internal static int globalsVersion;
        static void SetGlobal(int id, object value)
        {
            if (globals.TryGetValue(id, out var old) && Equals(old, value)) return;
            globals[id] = value; globalsVersion++;
        }
        public static void SetGlobalVector(string name, Vector4 value) => SetGlobal(PropertyToID(name), value);
        public static void SetGlobalVector(int nameID, Vector4 value) => SetGlobal(nameID, value);
        public static void SetGlobalFloat(string name, float value) => SetGlobal(PropertyToID(name), value);
        public static void SetGlobalFloat(int nameID, float value) => SetGlobal(nameID, value);
        public static void SetGlobalColor(string name, Color value) => SetGlobal(PropertyToID(name), value);
        public static void SetGlobalColor(int nameID, Color value) => SetGlobal(nameID, value);
        public static void SetGlobalTexture(string name, Texture value) => SetGlobal(PropertyToID(name), value);
        public static void SetGlobalTexture(int nameID, Texture value) => SetGlobal(nameID, value);
        public static void SetGlobalMatrix(string name, Matrix4x4 value) => SetGlobal(PropertyToID(name), value);
        public static void SetGlobalInt(string name, int value) => SetGlobal(PropertyToID(name), (float)value);
        public static Vector4 GetGlobalVector(string name) => globals.TryGetValue(PropertyToID(name), out var v) && v is Vector4 vec ? vec : Vector4.zero;
        public static float GetGlobalFloat(string name) => globals.TryGetValue(PropertyToID(name), out var v) && v is float f ? f : 0f;
        public static void EnableKeyword(string keyword) { }
        public static void DisableKeyword(string keyword) { }
    }

    /// Material properties by id. Renderers translate them to Godot shader
    /// parameters when the host publishes the frame.
    public class Material : Object
    {
        static readonly int mainTextureOffsetId = Shader.PropertyToID("_MainTex_ST.offset");
        static readonly int mainTextureScaleId = Shader.PropertyToID("_MainTex_ST.scale");
        [NonSerialized] internal readonly Dictionary<int, object> properties;
        [NonSerialized] internal readonly HashSet<string> keywords = new();
        [NonSerialized] internal int version;
        /// Called on every change (DrawSchedule wakes the draws that use the material).
        internal static Action<Material> HostChanged;
        void Changed() { version++; HostChanged?.Invoke(this); }
        /// Host renderer's record of this material's last publication (MaterialBridge).
        [NonSerialized] internal object hostStamp;
        internal static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        internal Texture MainTextureFast => properties.TryGetValue(MainTexId, out var value) ? value as Texture : null;
        [NonSerialized] public Godot.Material godotMaterial;

        public Material(Shader shader) : this() { this.shader = shader; }

        public Material(Material source)
        {
            properties = new(source.properties);
            shader = source.shader;
            name = source.name;
            renderQueue = source.renderQueue;
            foreach (var k in source.keywords) keywords.Add(k);
            var backing = source.godotMaterial;
            if (shader?.name is ("CustomBackGroundHole" or "MonoHole") &&
                backing is Godot.ShaderMaterial material && material.GetType() == typeof(Godot.ShaderMaterial))
            {
                using var script = material.GetScript();
                if (script.VariantType == Godot.Variant.Type.Nil)
                {
                    // A plain ShaderMaterial has only shallow storage properties. Godot
                    // enumerates and normalizes the source's live shader parameters in
                    // both paths, including the renderer-specific default for tint.
                    var copy = new Godot.ShaderMaterial();
                    copy.CopyFromResource(material);
                    godotMaterial = copy;
                    return;
                }
            }
            godotMaterial = backing?.Duplicate() as Godot.Material;
        }

        internal Material()
        {
            properties = new();
        }

        // Every change bumps `version`; renderers skip republishing unchanged materials.
        Shader shaderValue;
        public Shader shader { get => shaderValue; set { if (!ReferenceEquals(shaderValue, value)) { shaderValue = value; Changed(); } } }
        int renderQueueValue = -1;
        public int renderQueue { get => renderQueueValue; set { if (renderQueueValue != value) { renderQueueValue = value; Changed(); } } }
        public string[] shaderKeywords { get => new List<string>(keywords).ToArray(); set { keywords.Clear(); foreach (var k in value) keywords.Add(k); Changed(); } }
        public int passCount => 1;

        public Color color { get => GetColor("_Color"); set => SetColor("_Color", value); }
        public Texture mainTexture { get => GetTexture("_MainTex"); set => SetTexture("_MainTex", value); }
        public Vector2 mainTextureOffset { get => Get(mainTextureOffsetId, Vector2.zero); set => Set(mainTextureOffsetId, value); }
        public Vector2 mainTextureScale { get => Get(mainTextureScaleId, Vector2.one); set => Set(mainTextureScaleId, value); }

        void Set(int id, object value)
        {
            properties[id] = value;
            Changed();
        }

        T Get<T>(int id, T fallback) => properties.TryGetValue(id, out var v) && v is T typed ? typed : fallback;

        public bool HasProperty(string name) => properties.ContainsKey(Shader.PropertyToID(name)) || godotMaterial != null;
        public bool HasProperty(int nameID) => properties.ContainsKey(nameID) || godotMaterial != null;

        public void SetColor(string name, Color value) => Set(Shader.PropertyToID(name), value);
        public void SetColor(int nameID, Color value) => Set(nameID, value);
        public Color GetColor(string name) => Get(Shader.PropertyToID(name), Color.white);
        public Color GetColor(int nameID) => Get(nameID, Color.white);
        static bool Same(object a, object b) => b is Texture ? ReferenceEquals(a, b) : Equals(a, b);
        /// Replace the contents with `other`'s; the version moves only if they differ.
        internal void CopyFrom(MaterialPropertyBlock other)
        {
            if (properties.Count == other.properties.Count)
            {
                bool same = true;
                foreach (var pair in other.properties)
                    if (!properties.TryGetValue(pair.Key, out var old) || !Same(old, pair.Value)) { same = false; break; }
                if (same) return;
            }
            properties.Clear();
            foreach (var pair in other.properties) properties[pair.Key] = pair.Value;
            Changed();
        }
        public void SetFloat(string name, float value) => Set(Shader.PropertyToID(name), value);
        public void SetFloat(int nameID, float value) => Set(nameID, value);
        public float GetFloat(string name) => Get(Shader.PropertyToID(name), 0f);
        public float GetFloat(int nameID) => Get(nameID, 0f);
        public void SetInt(string name, int value) => Set(Shader.PropertyToID(name), (float)value);
        public void SetInt(int nameID, int value) => Set(nameID, (float)value);
        public int GetInt(string name) => (int)GetFloat(name);
        public void SetVector(string name, Vector4 value) => Set(Shader.PropertyToID(name), value);
        public void SetVector(int nameID, Vector4 value) => Set(nameID, value);
        public Vector4 GetVector(string name) => Get(Shader.PropertyToID(name), Vector4.zero);
        public Vector4 GetVector(int nameID) => Get(nameID, Vector4.zero);
        public void SetMatrix(string name, Matrix4x4 value) => Set(Shader.PropertyToID(name), value);
        public void SetTexture(string name, Texture value) => Set(Shader.PropertyToID(name), value);
        public void SetTexture(int nameID, Texture value) => Set(nameID, value);
        public Texture GetTexture(string name) => Get<Texture>(Shader.PropertyToID(name), null);
        public Texture GetTexture(int nameID) => Get<Texture>(nameID, null);
        public void SetTextureOffset(string name, Vector2 value) => Set(Shader.PropertyToID(name + "_ST.offset"), value);
        public void SetTextureOffset(int nameID, Vector2 value) => Set(Shader.PropertyToID(Shader.NameOf(nameID) + "_ST.offset"), value);
        public Vector2 GetTextureOffset(string name) => Get(Shader.PropertyToID(name + "_ST.offset"), Vector2.zero);
        public void SetTextureScale(string name, Vector2 value) => Set(Shader.PropertyToID(name + "_ST.scale"), value);
        public void SetTextureScale(int nameID, Vector2 value) => Set(Shader.PropertyToID(Shader.NameOf(nameID) + "_ST.scale"), value);
        public Vector2 GetTextureScale(string name) => Get(Shader.PropertyToID(name + "_ST.scale"), Vector2.one);
        public void EnableKeyword(string keyword) { keywords.Add(keyword); Changed(); }
        public void DisableKeyword(string keyword) { keywords.Remove(keyword); Changed(); }
        public bool IsKeywordEnabled(string keyword) => keywords.Contains(keyword);
        public bool SetPass(int pass) => true;
        [NonSerialized] readonly Dictionary<string, string> tags = new();
        public void SetOverrideTag(string tag, string val) => tags[tag] = val;
        public string GetTag(string tag, bool searchFallbacks) => GetTag(tag, searchFallbacks, "");
        public string GetTag(string tag, bool searchFallbacks, string defaultValue) => tags.TryGetValue(tag, out var v) ? v : defaultValue;
        public void CopyPropertiesFromMaterial(Material mat)
        {
            foreach (var pair in mat.properties) properties[pair.Key] = pair.Value;
            Changed();
        }
    }

    public sealed class MaterialPropertyBlock
    {
        internal readonly Dictionary<int, object> properties = new();
        /// Bumped by every change of contents, so the host can skip republishing
        /// an unchanged block (writes go through the setters or Clear).
        internal int version;

        public bool isEmpty => properties.Count == 0;
        public void Clear() { if (properties.Count == 0) return; properties.Clear(); version++; }
        internal void Set(int nameID, object value)
        {
            if (properties.TryGetValue(nameID, out var old) && Same(old, value)) return;
            properties[nameID] = value; version++;
        }
        static bool Same(object a, object b) => b is Texture ? ReferenceEquals(a, b) : Equals(a, b);
        /// Replace the contents with `other`'s; the version moves only if they differ.
        internal void CopyFrom(MaterialPropertyBlock other)
        {
            if (properties.Count == other.properties.Count)
            {
                bool same = true;
                foreach (var pair in other.properties)
                    if (!properties.TryGetValue(pair.Key, out var old) || !Same(old, pair.Value)) { same = false; break; }
                if (same) return;
            }
            properties.Clear();
            foreach (var pair in other.properties) properties[pair.Key] = pair.Value;
            version++;
        }
        public void SetFloat(string name, float value) => Set(Shader.PropertyToID(name), value);
        public void SetFloat(int nameID, float value) => Set(nameID, value);
        public void SetColor(string name, Color value) => Set(Shader.PropertyToID(name), value);
        public void SetColor(int nameID, Color value) => Set(nameID, value);
        public void SetVector(string name, Vector4 value) => Set(Shader.PropertyToID(name), value);
        public void SetVector(int nameID, Vector4 value) => Set(nameID, value);
        public void SetTexture(string name, Texture value) => Set(Shader.PropertyToID(name), value);
        public void SetTexture(int nameID, Texture value) => Set(nameID, value);
        public float GetFloat(string name) => properties.TryGetValue(Shader.PropertyToID(name), out var v) && v is float f ? f : 0f;
        public Color GetColor(string name) => properties.TryGetValue(Shader.PropertyToID(name), out var v) && v is Color c ? c : Color.clear;
        public Vector4 GetVector(string name) => properties.TryGetValue(Shader.PropertyToID(name), out var v) && v is Vector4 c ? c : Vector4.zero;
    }

    public sealed class Mesh : Object
    {
        [NonSerialized] public Godot.Mesh godotMesh;
        /// Imported vertex data; the host builds godotMesh from it on demand.
        [NonSerialized] public object source;
        /// Fills the Unity-side arrays from `source` on first access.
        [NonSerialized] public Action<Mesh> loadArrays;
        // Host collision acceleration shares the mesh's lifetime, just as the
        // rendered geometry does. Keep it out of serialized/cloned asset data.
        [NonSerialized] internal object physicsQueryGeometry;

        Vector3[] vertices_ = Array.Empty<Vector3>(), normals_ = Array.Empty<Vector3>();
        Vector2[] uv_ = Array.Empty<Vector2>();
        Color[] colors_ = Array.Empty<Color>();
        int[] triangles_ = Array.Empty<int>();

        [NonSerialized] ReadAgain again;
        /// The file couldn't be read: the arrays are empty for now, and nothing made from them is to be kept.
        internal bool Unread => loadArrays != null && again.Tried;
        internal bool ReadsNow
        {
            get
            {
                if (!again.Now) return false;
                if (!ReadAgain.FolderGone) return true;
                again.Failed();
                return false;
            }
        }
        /// An exception would end the script that asks, or the frame of the host that builds it.
        internal void ReadFailed(Exception e)
        {
            if (!again.Tried) Debug.LogWarning($"Model {name} could not be read: {e.Message}");
            again.Failed();
            ReadAgain.Folder();
        }

        void Ensure()
        {
            if (loadArrays == null || !ReadsNow) return;
            var load = loadArrays;
            loadArrays = null;
            try { load(this); }
            catch (Exception e) when (KatamariReroll.Data.UnreadFiles.Unreadable(e)) { loadArrays = load; ReadFailed(e); }
            catch { loadArrays = load; again.Failed(); throw; }
        }

        public Vector3[] vertices { get { Ensure(); return vertices_; } set { Ensure(); vertices_ = value; } }
        public Vector3[] normals { get { Ensure(); return normals_; } set { Ensure(); normals_ = value; } }
        public Vector2[] uv { get { Ensure(); return uv_; } set { Ensure(); uv_ = value; } }
        public Color[] colors { get { Ensure(); return colors_; } set { Ensure(); colors_ = value; } }
        public int[] triangles { get { Ensure(); return triangles_; } set { Ensure(); triangles_ = value; } }
        public Bounds bounds { get; set; }
        public int vertexCount => vertices.Length;
        public int subMeshCount { get; set; } = 1;
        public bool isReadable => true;
        public Matrix4x4[] bindposes { get; set; } = Array.Empty<Matrix4x4>();

        public void Clear() => Clear(true);

        public void Clear(bool keepVertexLayout)
        {
            vertices = Array.Empty<Vector3>();
            normals = Array.Empty<Vector3>();
            uv = Array.Empty<Vector2>();
            colors = Array.Empty<Color>();
            triangles = Array.Empty<int>();
        }

        public void RecalculateBounds()
        {
            if (vertices.Length == 0) { bounds = default; return; }
            var b = new Bounds(vertices[0], Vector3.zero);
            foreach (var v in vertices) b.Encapsulate(v);
            bounds = b;
        }

        public void RecalculateNormals() { }
        public void MarkDynamic() { }
        public int[] GetTriangles(int submesh) => triangles;
        public void SetTriangles(int[] triangles, int submesh) => this.triangles = triangles;
        public void SetVertices(List<Vector3> inVertices) => vertices = inVertices.ToArray();
        public void SetUVs(int channel, List<Vector2> uvs) { if (channel == 0) uv = uvs.ToArray(); }
        public void SetColors(List<Color> inColors) => colors = inColors.ToArray();

        // Combined meshes keep their sources; the host draws each instance.
        [NonSerialized] public CombineInstance[] combined;
        public void CombineMeshes(CombineInstance[] combine) => CombineMeshes(combine, true, true);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes) => CombineMeshes(combine, mergeSubMeshes, true);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes, bool useMatrices) => CombineMeshes(combine, mergeSubMeshes, useMatrices, false);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes, bool useMatrices, bool hasLightmapData) => combined = (CombineInstance[])combine.Clone();
    }

    public sealed class Font : Object
    {
        Godot.Font font;
        bool fallbacksApplied;
        [NonSerialized] int fallbacksOf;
        static int lateFonts;
        Godot.FontFile bareFile;
        // Unity's m_FallbackFonts, in source order.
        [NonSerialized] internal Font[] fallbackFonts;

        public Godot.Font godotFont
        {
            get { if (!fallbacksApplied || fallbacksOf != lateFonts) { fallbacksApplied = true; fallbacksOf = lateFonts; ApplyFallbacks(); } return font; }
            set => font = value;
        }

        /// The file could not be read at first (UnreadFiles). The fonts that fall back to this one take it in too.
        internal void FileCame(Godot.FontFile file) { font = file; lateFonts++; }

        // A copy without fallbacks: Godot refuses cyclic fallback chains, and REROLL's
        // King and HUD fonts fall back to each other.
        Godot.FontFile BareFile => bareFile ??= font is Godot.FontFile file ? FontFile(file.Data) : null;

        /// A Godot font that lays text out as Unity's TextGenerator does: every glyph
        /// advances a whole number of pixels (m_ShouldRoundAdvanceValue), with no kerning,
        /// ligatures or hinting. Measured on REROLL's PC build.
        internal static Godot.FontFile FontFile(byte[] data)
        {
            var server = Godot.TextServerManager.GetPrimaryInterface();
            var features = new Godot.Collections.Dictionary { [server.NameToTag("kern")] = 0, [server.NameToTag("liga")] = 0 };
            using var own = KatamariReroll.Host.Render.EngineValues.Own(features);
            return new Godot.FontFile
            {
                Data = data,
                Hinting = Godot.TextServer.Hinting.None,
                SubpixelPositioning = Godot.TextServer.SubpixelPositioning.Disabled,
                KeepRoundingRemainders = false,
                OpentypeFeatureOverrides = features,
            };
        }

        // Missing glyphs (kingtalk_union has no space or hyphen) come from the font's own
        // fallback chain, as in Unity, before Godot looks at system fonts.
        void ApplyFallbacks()
        {
            if (font is not Godot.FontFile file || fallbackFonts == null || fallbackFonts.Length == 0) return;
            var chain = new Godot.Collections.Array<Godot.Font>();
            using var own = KatamariReroll.Host.Render.EngineValues.Own((Godot.Collections.Array)chain);
            var seen = new System.Collections.Generic.HashSet<Font> { this };
            AddFallbacks(this, chain, seen);
            file.Fallbacks = chain;
        }

        static void AddFallbacks(Font source, Godot.Collections.Array<Godot.Font> chain, System.Collections.Generic.HashSet<Font> seen)
        {
            if (source.fallbackFonts == null) return;
            foreach (var fallback in source.fallbackFonts)
            {
                if (fallback == null || !seen.Add(fallback)) continue;
                if (fallback.BareFile is { } bare) chain.Add(bare);
                AddFallbacks(fallback, chain, seen);
            }
        }
        public Material material { get; set; }
        public int fontSize { get; internal set; }
        public bool dynamic => true;
        public bool HasCharacter(char c) => true;
        public void RequestCharactersInTexture(string characters) { }
        public void RequestCharactersInTexture(string characters, int size) { }
        public void RequestCharactersInTexture(string characters, int size, FontStyle style) { }
    }

    public enum FontStyle { Normal, Bold, Italic, BoldAndItalic }

    public sealed class TextAsset : Object
    {
        readonly Func<byte[]> read;
        byte[] data;

        public TextAsset() : this("") { }
        public TextAsset(string text) { data = System.Text.Encoding.UTF8.GetBytes(text); }
        internal TextAsset(string name, byte[] bytes) { this.name = name; data = bytes; }
        /// Read when it is first asked for.
        internal TextAsset(string name, Func<byte[]> read) { this.name = name; this.read = read; }

        /// The bytes for a caller that keeps them itself; any thread.
        internal byte[] ReadBytes() => data ?? read();

        public string text => System.Text.Encoding.UTF8.GetString(bytes);
        public byte[] bytes => data ??= read();
        public override string ToString() => text;
    }

    public sealed class AnimationClip : Object
    {
        internal AnimationEvent[] eventData = Array.Empty<AnimationEvent>();
        public AnimationEvent[] events
        {
            get => Array.ConvertAll(eventData,e=>e.Copy());
            set
            {
                eventData=Array.ConvertAll(value??Array.Empty<AnimationEvent>(),e=>e.Copy());
                eventData=eventData.OrderBy(e=>e.time).ToArray();
            }
        }
        public void AddEvent(AnimationEvent evt)
        {
            var added=new AnimationEvent[eventData.Length+1];Array.Copy(eventData,added,eventData.Length);
            added[^1]=evt.Copy();events=added;
        }
        /// Imported clip data for the host's animation backend.
        [NonSerialized] public object source;
        public Object[] objectReferences { get; internal set; } = Array.Empty<Object>();
        public float length { get; internal set; }
        public float frameRate { get; internal set; } = 30f;
        public bool isLooping { get; internal set; }
        public WrapMode wrapMode { get; set; }
        public bool legacy { get; set; }
    }

    public enum WrapMode { Once = 1, Loop = 2, PingPong = 4, Default = 0, ClampForever = 8, Clamp = 1 }

    public class RuntimeAnimatorController : Object
    {
        /// Imported controller data for the host's animator backend.
        [NonSerialized] public object source;
        public AnimationClip[] animationClips { get; internal set; } = Array.Empty<AnimationClip>();
    }

    public sealed class AnimatorOverrideController : RuntimeAnimatorController
    {
        public RuntimeAnimatorController runtimeAnimatorController { get; set; }
        readonly Dictionary<AnimationClip, AnimationClip> overrides = new();

        public AnimationClip this[AnimationClip original]
        {
            get => overrides.TryGetValue(original, out var clip) ? clip : original;
            set => overrides[original] = value;
        }
    }
}

namespace UnityEngine
{
    public struct RenderBuffer
    {
        internal RenderTexture texture;
        internal bool depth;
    }

    public struct CombineInstance
    {
        public Mesh mesh { get; set; }
        public int subMeshIndex { get; set; }
        public Matrix4x4 transform { get; set; }
    }

    public sealed class AssetBundleManifest : Object
    {
        internal string[] bundles = Array.Empty<string>();
        internal Dictionary<string, string[]> dependencies = new();
        public string[] GetAllAssetBundles() => (string[])bundles.Clone();
        public string[] GetAllDependencies(string assetBundleName) => dependencies.TryGetValue(assetBundleName, out var d) ? (string[])d.Clone() : Array.Empty<string>();
        public string[] GetDirectDependencies(string assetBundleName) => GetAllDependencies(assetBundleName);
        public string[] GetAllAssetBundlesWithVariant() => Array.Empty<string>();
    }
}
