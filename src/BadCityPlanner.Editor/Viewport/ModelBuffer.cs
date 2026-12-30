using System.Numerics;
using System.Runtime.InteropServices;
using BadCityPlanner.Editor.Models;
using Silk.NET.OpenGL;
using SkiaSharp;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>One model on the graphics card, with all the places where it stands.</summary>
internal sealed class ModelBuffer
{
    /// <summary>Larger textures are shrunk: this is a map, not a portrait.</summary>
    private const int MaxTexture = 1024;

    private readonly GL _gl;
    private readonly TriangleMesh _model;
    private readonly uint _vao, _vertices, _indices, _instances;
    private readonly uint[] _textures;
    private uint _count;

    public unsafe ModelBuffer(GL gl, TriangleMesh model)
    {
        (_gl, _model) = (gl, model);
        _vao = gl.GenVertexArray();
        (_vertices, _indices, _instances) = (gl.GenBuffer(), gl.GenBuffer(), gl.GenBuffer());
        gl.BindVertexArray(_vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vertices);
        gl.BufferData<ModelVertex>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(model.Vertices), BufferUsageARB.StaticDraw);
        gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _indices);
        gl.BufferData<uint>(BufferTargetARB.ElementArrayBuffer, CollectionsMarshal.AsSpan(model.Indices), BufferUsageARB.StaticDraw);
        var at = 0;
        foreach (var (location, numbers) in new[] { (0u, 3), (1u, 3), (2u, 2), (3u, 4) })
        {
            gl.EnableVertexAttribArray(location);
            gl.VertexAttribPointer(location, numbers, VertexAttribPointerType.Float, false, (uint)sizeof(ModelVertex), (void*)at);
            at += numbers * sizeof(float);
        }
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _instances);
        for (uint column = 0; column < 5; column++)
        {
            gl.EnableVertexAttribArray(4 + column);
            gl.VertexAttribPointer(4 + column, 4, VertexAttribPointerType.Float, false, (uint)sizeof(SolidInstance), (void*)(column * sizeof(Vector4)));
            gl.VertexAttribDivisor(4 + column, 1);
        }
        gl.BindVertexArray(0);
        _textures = [.. model.Images.Select(LoadTexture)];
    }

    public void SetInstances(List<SolidInstance> instances)
    {
        _count = (uint)instances.Count;
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _instances);
        _gl.BufferData<SolidInstance>(BufferTargetARB.ArrayBuffer, CollectionsMarshal.AsSpan(instances), BufferUsageARB.DynamicDraw);
    }

    /// <summary>Draws all of them with the model program, which must be active.</summary>
    public unsafe void Draw(Func<string, int> uniform)
    {
        _gl.BindVertexArray(_vao);
        foreach (var part in _model.Parts)
        {
            _gl.Uniform4(uniform("uColor"), part.Color);
            _gl.Uniform3(uniform("uGlow"), part.Glow);
            _gl.Uniform1(uniform("uCutoff"), part.Cutoff);
            _gl.Uniform1(uniform("uTwoSided"), part.TwoSided ? 1f : 0);
            _gl.Uniform1(uniform("uObjectColor"), part.HasObjectColor ? 1f : 0);
            var texture = part.Image is { } image ? _textures[image] : 0;
            _gl.Uniform1(uniform("uHasTexture"), texture == 0 ? 0f : 1);
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.DrawElementsInstanced(PrimitiveType.Triangles, (uint)part.IndexCount, DrawElementsType.UnsignedInt, (void*)(part.FirstIndex * sizeof(uint)), _count);
        }
        _gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    public void Delete()
    {
        foreach (var buffer in new[] { _vertices, _indices, _instances }) _gl.DeleteBuffer(buffer);
        foreach (var texture in _textures) _gl.DeleteTexture(texture);
        _gl.DeleteVertexArray(_vao);
    }

    /// <summary>Returns 0 for an image that cannot be read; its parts then only have their colour.</summary>
    private uint LoadTexture(byte[] bytes)
    {
        using var original = SKBitmap.Decode(bytes);
        if (original is null) return 0;
        var scale = Math.Min(1f, MaxTexture / (float)Math.Max(original.Width, original.Height));
        var info = new SKImageInfo(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = original.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        if (bitmap is null) return 0;
        var texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.TexImage2D<byte>(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)info.Width, (uint)info.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, bitmap.GetPixelSpan());
        _gl.GenerateMipmap(TextureTarget.Texture2D);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.BindTexture(TextureTarget.Texture2D, 0);
        return texture;
    }
}
