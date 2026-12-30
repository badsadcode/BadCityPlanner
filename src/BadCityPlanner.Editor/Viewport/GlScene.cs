using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using BadCityPlanner.Editor.Models;
using Silk.NET.OpenGL;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>Draws the world with OpenGL. Knows nothing about tools or selection.</summary>
public sealed class GlScene : OpenGlControlBase
{
    private GL _gl = null!;
    private uint _emptyVao, _solidVao, _solidBuffer, _instanceBuffer;
    private uint _skyProgram, _copyProgram, _flatProgram, _solidProgram, _modelProgram;
    private uint _sampledFrame, _colorBuffer, _depthBuffer, _resolvedFrame, _resolvedTexture;
    private PixelSize _frameSize;
    private FlatBuffer _flat = null!;
    private readonly Dictionary<SolidMesh, (int First, uint Count)> _meshRanges = [];
    private readonly Dictionary<SolidMesh, (int First, uint Count)> _instanceRanges = [];
    private readonly Dictionary<TriangleMesh, ModelBuffer> _models = [];
    private readonly Dictionary<string, int> _modelUniforms = [];
    private SceneGeometry? _pendingGeometry, _geometry;

    public Camera Camera { get; set; } = new();
    public bool ShowGrid { get; set; } = true;
    public bool ShowContours { get; set; }

    /// <summary>False until the first frame. Avalonia only logs when it cannot start OpenGL.</summary>
    public bool HasRendered { get; private set; }

    public void SetGeometry(SceneGeometry geometry)
    {
        _pendingGeometry = _geometry = geometry;
        RequestNextFrameRendering();
    }

    protected override void OnOpenGlInit(GlInterface glInterface)
    {
        _gl = GL.GetApi(glInterface.GetProcAddress);
        var header = GlVersion.Type == GlProfileType.OpenGLES
            ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
            : "#version 330 core\n";
        _skyProgram = Compile(header, Shaders.FullscreenVertex, Shaders.SkyFragment);
        _copyProgram = Compile(header, Shaders.FullscreenVertex, Shaders.CopyFragment);
        _flatProgram = Compile(header, Shaders.FlatVertex, Shaders.FlatFragment);
        _solidProgram = Compile(header, Shaders.SolidVertex, Shaders.SolidFragment);
        _modelProgram = Compile(header, Shaders.ModelVertex, Shaders.ModelFragment);
        _modelUniforms.Clear();

        _emptyVao = _gl.GenVertexArray();
        _flat = new FlatBuffer(_gl);
        CreateSolidLayout();
        // The context may have been lost and recreated, so upload what we last had.
        _pendingGeometry = _geometry;
        _frameSize = default;
    }

    protected override void OnOpenGlDeinit(GlInterface glInterface)
    {
        DeleteFrame();
        foreach (var buffer in new[] { _solidBuffer, _instanceBuffer }) _gl.DeleteBuffer(buffer);
        foreach (var vao in new[] { _emptyVao, _solidVao }) _gl.DeleteVertexArray(vao);
        _flat.Delete();
        foreach (var model in _models.Values) model.Delete();
        _models.Clear();
        foreach (var program in new[] { _skyProgram, _copyProgram, _flatProgram, _solidProgram, _modelProgram }) _gl.DeleteProgram(program);
    }

    protected override void OnOpenGlRender(GlInterface glInterface, int targetFrame)
    {
        HasRendered = true;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = new PixelSize(Math.Max(1, (int)(Bounds.Width * scaling)), Math.Max(1, (int)(Bounds.Height * scaling)));
        if (size != _frameSize) CreateFrame(size);
        if (_pendingGeometry is not null) Upload(_pendingGeometry);
        _pendingGeometry = null;

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sampledFrame);
        _gl.Viewport(0, 0, (uint)size.Width, (uint)size.Height);
        _gl.Disable(EnableCap.Blend);
        _gl.Disable(EnableCap.CullFace);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.DepthMask(true);
        _gl.Clear(ClearBufferMask.DepthBufferBit | ClearBufferMask.StencilBufferBit);
        _gl.Disable(EnableCap.DepthTest);

        DrawFullscreen(_skyProgram, () => _gl.Uniform1(Location(_skyProgram, "uHorizon"), Camera.Horizon));

        UseWorldProgram(_flatProgram);
        _gl.Uniform1(Location(_flatProgram, "uGridOpacity"), ShowGrid ? 0.22f : 0);
        _gl.Uniform1(Location(_flatProgram, "uContourStep"), ShowContours ? 5f : 0);
        _flat.Bind();
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.PolygonOffset(-1.5f, -16);
        foreach (var batch in _flat.Batches) DrawFlat(batch);

        _gl.Enable(EnableCap.DepthTest);
        UseWorldProgram(_solidProgram);
        DrawSolids();
        DrawModels();
        _gl.Disable(EnableCap.DepthTest);

        // Resolve into our own texture first: a direct resolve needs identical pixel formats, and we do not pick the target's.
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _sampledFrame);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolvedFrame);
        _gl.BlitFramebuffer(0, 0, size.Width, size.Height, 0, 0, size.Width, size.Height,
            ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)targetFrame);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _resolvedTexture);
        DrawFullscreen(_copyProgram, () => _gl.Uniform1(Location(_copyProgram, "uImage"), 0));
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        _gl.BindVertexArray(0);
        _gl.UseProgram(0);
    }

    /// <summary>
    /// Paint lies exactly on the ground, so it is pulled slightly towards the camera to win from it,
    /// and leaves the depth alone so that the next coat of paint wins again.
    /// </summary>
    private void DrawFlat(FlatBatch batch)
    {
        var (pass, first, count) = batch;
        if (pass == FlatPass.Hole)
        {
            OpenHole(first, count);
            return;
        }
        if (pass == FlatPass.Backdrop) _gl.Disable(EnableCap.DepthTest);
        else _gl.Enable(EnableCap.DepthTest);
        var onTop = pass is FlatPass.Paint or FlatPass.Water or FlatPass.DeckPaint;
        if (onTop) _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.DepthMask(!onTop);
        _gl.DrawArrays(PrimitiveType.Triangles, first, (uint)count);
        _gl.Disable(EnableCap.PolygonOffsetFill);
        _gl.DepthMask(true);
        if (pass != FlatPass.Water) return;

        // Now only the depth, at its true height: this hides the bottom, but not islands painted on the surface.
        _gl.ColorMask(false, false, false, false);
        _gl.DrawArrays(PrimitiveType.Triangles, first, (uint)count);
        _gl.ColorMask(true, true, true, true);
    }

    /// <summary>
    /// Marks the pixels where the opening itself is what you see of the ground, not a hill or water in front
    /// of it, and forgets the depth there. Whatever is drawn next shows through the ground.
    /// </summary>
    private void OpenHole(int first, int count)
    {
        _gl.ColorMask(false, false, false, false);
        _gl.Enable(EnableCap.StencilTest);
        _gl.Enable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.DepthMask(false);
        _gl.StencilFunc(StencilFunction.Always, 1, 0xff);
        _gl.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Replace);
        _gl.DrawArrays(PrimitiveType.Triangles, first, (uint)count);
        _gl.Disable(EnableCap.PolygonOffsetFill);

        // The full screen triangle is as far away as possible. It also wipes the marks for the next frame.
        _gl.DepthMask(true);
        _gl.DepthFunc(DepthFunction.Always);
        _gl.StencilFunc(StencilFunction.Equal, 1, 0xff);
        _gl.StencilOp(StencilOp.Keep, StencilOp.Zero, StencilOp.Zero);
        DrawFullscreen(_skyProgram, () => { });
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.Disable(EnableCap.StencilTest);
        _gl.ColorMask(true, true, true, true);
        _gl.UseProgram(_flatProgram);
        _flat.Bind();
    }

    private void DrawFullscreen(uint program, Action setUniforms)
    {
        _gl.UseProgram(program);
        setUniforms();
        _gl.BindVertexArray(_emptyVao);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
    }

    private unsafe void UseWorldProgram(uint program)
    {
        _gl.UseProgram(program);
        var viewProjection = Camera.ViewProjection;
        _gl.UniformMatrix4(Location(program, "uViewProjection"), 1, false, (float*)&viewProjection);
        var eye = Camera.Eye;
        _gl.Uniform3(Location(program, "uEye"), eye.X, eye.Y, eye.Z);
        _gl.Uniform1(Location(program, "uFogDistance"), Camera.TopDown ? 0 : Camera.Distance * 4 + 1500);
    }

    private unsafe void DrawSolids()
    {
        _gl.BindVertexArray(_solidVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _instanceBuffer);
        foreach (var (mesh, instances) in _instanceRanges)
        {
            if (instances.Count == 0) continue;
            // GLES 3.0 has no base instance, so point the attributes at this mesh's part of the buffer.
            var start = instances.First * sizeof(SolidInstance);
            for (uint column = 0; column < 5; column++)
                _gl.VertexAttribPointer(2 + column, 4, VertexAttribPointerType.Float, false,
                    (uint)sizeof(SolidInstance), (void*)(start + column * sizeof(Vector4)));
            var range = _meshRanges[mesh];
            _gl.DrawArraysInstanced(PrimitiveType.Triangles, range.First, range.Count, instances.Count);
        }
    }

    private void DrawModels()
    {
        if (_models.Count == 0) return;
        UseWorldProgram(_modelProgram);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.Uniform1(UniformOf("uImage"), 0);
        foreach (var model in _models.Values) model.Draw(UniformOf);

        int UniformOf(string name)
        {
            if (!_modelUniforms.TryGetValue(name, out var location)) _modelUniforms[name] = location = Location(_modelProgram, name);
            return location;
        }
    }

    private void Upload(SceneGeometry geometry)
    {
        _flat.Update(geometry.Flat);
        foreach (var gone in _models.Keys.Where(m => !geometry.Models.ContainsKey(m)).ToList())
        {
            _models[gone].Delete();
            _models.Remove(gone);
        }
        foreach (var (model, places) in geometry.Models)
        {
            if (!_models.TryGetValue(model, out var buffer)) _models[model] = buffer = new ModelBuffer(_gl, model);
            buffer.SetInstances(places);
        }
        var instances = new List<SolidInstance>();
        foreach (var (mesh, list) in geometry.Solids)
        {
            _instanceRanges[mesh] = (instances.Count, (uint)list.Count);
            instances.AddRange(list);
        }
        Fill(_instanceBuffer, instances);
    }

    private void Fill<T>(uint buffer, List<T> data) where T : unmanaged
    {
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, buffer);
        _gl.BufferData<T>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(data), BufferUsageARB.DynamicDraw);
    }

    private unsafe void CreateSolidLayout()
    {
        var vertices = new List<SolidVertex>();
        foreach (var mesh in Enum.GetValues<SolidMesh>())
        {
            var built = SolidMeshes.Build(mesh);
            _meshRanges[mesh] = (vertices.Count, (uint)built.Count);
            vertices.AddRange(built);
        }
        _solidVao = _gl.GenVertexArray();
        _solidBuffer = _gl.GenBuffer();
        _instanceBuffer = _gl.GenBuffer();
        _gl.BindVertexArray(_solidVao);
        Fill(_solidBuffer, vertices);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (uint)sizeof(SolidVertex), (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, (uint)sizeof(SolidVertex), (void*)sizeof(Vector3));
        for (uint column = 0; column < 5; column++)
        {
            _gl.EnableVertexAttribArray(2 + column);
            _gl.VertexAttribDivisor(2 + column, 1);
        }
    }

    private unsafe void CreateFrame(PixelSize size)
    {
        DeleteFrame();
        _frameSize = size;
        uint width = (uint)size.Width, height = (uint)size.Height;
        var samples = (uint)Math.Min(4, _gl.GetInteger(GLEnum.MaxSamples));

        _colorBuffer = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _colorBuffer);
        _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, InternalFormat.Rgba8, width, height);
        _depthBuffer = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthBuffer);
        _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, InternalFormat.Depth24Stencil8, width, height);
        _sampledFrame = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _sampledFrame);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _colorBuffer);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, _depthBuffer);
        CheckFrame();

        _resolvedTexture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _resolvedTexture);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _resolvedFrame = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _resolvedFrame);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _resolvedTexture, 0);
        CheckFrame();
    }

    private void CheckFrame()
    {
        var status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete) throw new InvalidOperationException($"Framebuffer is not usable: {status}");
    }

    private void DeleteFrame()
    {
        if (_frameSize == default) return;
        _gl.DeleteFramebuffer(_sampledFrame);
        _gl.DeleteFramebuffer(_resolvedFrame);
        _gl.DeleteRenderbuffer(_colorBuffer);
        _gl.DeleteRenderbuffer(_depthBuffer);
        _gl.DeleteTexture(_resolvedTexture);
        _frameSize = default;
    }

    private int Location(uint program, string uniform) => _gl.GetUniformLocation(program, uniform);

    private uint Compile(string header, string vertex, string fragment)
    {
        var program = _gl.CreateProgram();
        foreach (var (type, source) in new[] { (ShaderType.VertexShader, vertex), (ShaderType.FragmentShader, fragment) })
        {
            var shader = _gl.CreateShader(type);
            _gl.ShaderSource(shader, header + source);
            _gl.CompileShader(shader);
            if (_gl.GetShader(shader, ShaderParameterName.CompileStatus) == 0)
                throw new InvalidOperationException($"{type} does not compile: {_gl.GetShaderInfoLog(shader)}");
            _gl.AttachShader(program, shader);
            _gl.DeleteShader(shader);
        }
        _gl.LinkProgram(program);
        if (_gl.GetProgram(program, ProgramPropertyARB.LinkStatus) == 0)
            throw new InvalidOperationException($"Shader does not link: {_gl.GetProgramInfoLog(program)}");
        return program;
    }
}
