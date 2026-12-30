using System.Numerics;
using Silk.NET.OpenGL;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>A run of vertices that can be drawn in one go.</summary>
public readonly record struct FlatBatch(FlatPass Pass, int First, int Count);

/// <summary>
/// One big vertex buffer for all flat pieces. New pieces go into the free space at the end, so an edit
/// uploads only what changed. When the space runs out, everything is packed tightly in a new buffer.
/// </summary>
internal sealed class FlatBuffer(GL gl)
{
    private const int MinimumSpare = 500_000;

    private uint _vao, _buffer;
    private int _capacity, _end;
    private Dictionary<FlatPiece, int> _places = [];

    public List<FlatBatch> Batches { get; } = [];

    public void Bind() => gl.BindVertexArray(_vao);

    public void Update(List<(FlatPass Pass, FlatPiece Piece)> pieces)
    {
        var added = pieces.Select(p => p.Piece).Distinct().Where(p => !_places.ContainsKey(p)).ToList();
        if (_buffer == 0 || _end + added.Sum(p => p.Vertices.Length) > _capacity)
        {
            added = pieces.Select(p => p.Piece).Distinct().ToList();
            var needed = added.Sum(p => p.Vertices.Length);
            Create(needed + Math.Max(needed / 2, MinimumSpare));
        }

        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
        foreach (var piece in added) Upload(piece);

        Batches.Clear();
        var used = new Dictionary<FlatPiece, int>(pieces.Count);
        foreach (var (pass, piece) in pieces)
        {
            var (first, count) = (used[piece] = _places[piece], piece.Vertices.Length);
            // Neighbours in the buffer that follow each other on screen need only one draw call.
            if (Batches.Count > 0 && Batches[^1] is var last && last.Pass == pass && last.First + last.Count == first)
                Batches[^1] = last with { Count = last.Count + count };
            else Batches.Add(new(pass, first, count));
        }
        _places = used;
    }

    public void Delete()
    {
        gl.DeleteBuffer(_buffer);
        gl.DeleteVertexArray(_vao);
        _buffer = _vao = 0;
    }

    private unsafe void Upload(FlatPiece piece)
    {
        gl.BufferSubData<FlatVertex>(BufferTargetARB.ArrayBuffer, (nint)_end * sizeof(FlatVertex), piece.Vertices);
        _places[piece] = _end;
        _end += piece.Vertices.Length;
    }

    private unsafe void Create(int capacity)
    {
        if (_buffer != 0) Delete();
        _places.Clear();
        (_capacity, _end) = (capacity, 0);
        _vao = gl.GenVertexArray();
        _buffer = gl.GenBuffer();
        gl.BindVertexArray(_vao);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
        gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)((long)capacity * sizeof(FlatVertex)), null, BufferUsageARB.DynamicDraw);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (uint)sizeof(FlatVertex), (void*)0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, (uint)sizeof(FlatVertex), (void*)sizeof(Vector3));
    }
}
