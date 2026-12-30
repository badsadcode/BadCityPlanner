using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

/// <summary>The blocks of a building from above, front at the bottom. Drag them to move, drag their handles to resize.</summary>
public sealed class BuildingPlan : Control
{
    private const double HandleSize = 9;
    private const float Step = 0.5f;
    private static readonly IBrush Paper = Brush.Parse("#15121f"), Text = Brush.Parse("#a69dbd"), Accent = Brush.Parse("#ff5fa2");
    private static readonly IPen GridPen = new Pen(Brush.Parse("#272138")), BlockPen = new Pen(Brush.Parse("#a69dbd"), 1.2), SelectedPen = new Pen(Accent, 2);

    private BuildingViewModel? _model;
    private Vector2 _middle;
    private double _scale = 10;
    /// <summary>What is being dragged: the block as it was, where it was grabbed, and which handle, or 0, 0 for all of it.</summary>
    private (BuildingBlock Block, Vector2 At, Vector2 Handle, object Merge)? _drag;

    public BuildingPlan()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public BuildingViewModel? Model
    {
        get => _model;
        set
        {
            _model = value;
            if (value is not null) value.Changed += InvalidateVisual;
            InvalidateVisual();
        }
    }

    // The back is up, so the plan shows the building as someone in front of it would draw it.
    private Point ToScreen(Vector2 p) => new(Bounds.Width / 2 + (p.X - _middle.X) * _scale, Bounds.Height / 2 - (p.Y - _middle.Y) * _scale);
    private Vector2 FromScreen(Point p) => _middle + new Vector2((float)((p.X - Bounds.Width / 2) / _scale), (float)((Bounds.Height / 2 - p.Y) / _scale));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Paper, new Rect(Bounds.Size));
        if (_model is null) return;
        if (_drag is null)
        {
            // Everything stays in place during a drag, or it would run away from the pointer.
            var size = _model.Design.Size;
            _middle = _model.Design.Middle;
            _scale = Math.Min((Bounds.Width - 50) / Math.Max(12, size.X * 1.15), (Bounds.Height - 60) / Math.Max(12, size.Z * 1.15));
        }
        DrawGrid(context);
        // Higher blocks cover lower ones, like seen from above.
        foreach (var i in Order())
            if (i != _model.SelectedIndex) DrawBlock(context, _model.Design.Blocks[i], false);
        DrawBlock(context, _model.Block, true);
        foreach (var handle in Handles())
        {
            var at = ToScreen(HandleAt(_model.Block, handle));
            context.FillRectangle(Brushes.White, new Rect(at.X - HandleSize / 2, at.Y - HandleSize / 2, HandleSize, HandleSize), 2);
        }
        var front = Label("Front");
        context.DrawText(front, new((Bounds.Width - front.Width) / 2, Bounds.Height - front.Height - 4));
    }

    private void DrawGrid(DrawingContext context)
    {
        var step = _scale > 5 ? 1 : _scale > 1 ? 5 : 25;
        Vector2 min = FromScreen(new(0, Bounds.Height)), max = FromScreen(new(Bounds.Width, 0));
        for (var x = MathF.Ceiling(min.X / step) * step; x < max.X; x += step) context.DrawLine(GridPen, ToScreen(new(x, min.Y)), ToScreen(new(x, max.Y)));
        for (var y = MathF.Ceiling(min.Y / step) * step; y < max.Y; y += step) context.DrawLine(GridPen, ToScreen(new(min.X, y)), ToScreen(new(max.X, y)));
    }

    private void DrawBlock(DrawingContext context, BuildingBlock block, bool isSelected)
    {
        var fill = new SolidColorBrush(isSelected ? Color.Parse("#ff5fa2") : Color.Parse("#8d82ad"), isSelected ? 0.28 : 0.22);
        var at = ToScreen(block.Position);
        var size = new Size(block.Size.X * _scale, block.Size.Y * _scale);
        // The screen counts angles clockwise.
        using (context.PushTransform(Matrix.CreateRotation(-block.Turn * Math.PI / 180) * Matrix.CreateTranslation(at.X, at.Y)))
        {
            var rect = new Rect(new Point(-size.Width / 2, -size.Height / 2), size);
            if (block.Shape == BlockShape.Round) context.DrawEllipse(fill, isSelected ? SelectedPen : BlockPen, rect);
            else context.DrawRectangle(fill, isSelected ? SelectedPen : BlockPen, rect);
        }
        if (!isSelected) return;
        var label = Label($"{block.Size.X:0.##} × {block.Size.Y:0.##} m");
        if (label.Width < size.Width - 16 && label.Height < size.Height - 16) context.DrawText(label, new(at.X - label.Width / 2, at.Y - label.Height / 2));
    }

    private static FormattedText Label(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Text);

    private IEnumerable<int> Order() => Enumerable.Range(0, _model!.Design.Blocks.Length).OrderBy(i => _model.Design.Blocks[i].Top);

    private static IEnumerable<Vector2> Handles() =>
        from x in Enumerable.Range(-1, 3) from y in Enumerable.Range(-1, 3) where x != 0 || y != 0 select new Vector2(x, y);

    private static Vector2 HandleAt(BuildingBlock block, Vector2 handle) => block.ToBuilding(handle * block.Size / 2);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_model is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        var screen = e.GetPosition(this);
        var at = FromScreen(screen);
        var handles = Handles().Where(h => Distance(ToScreen(HandleAt(_model.Block, h)), screen) < HandleSize).ToList();
        if (handles.Count > 0) _drag = (_model.Block, at, handles.MinBy(h => Distance(ToScreen(HandleAt(_model.Block, h)), screen)), new object());
        else
        {
            // The selected block first, so that it can be moved from below another one.
            if (!_model.Block.Contains(at))
            {
                var hit = Order().Reverse().Where(i => _model.Design.Blocks[i].Contains(at)).DefaultIfEmpty(-1).First();
                if (hit < 0) return;
                _model.SelectedIndex = hit;
            }
            else if (e.ClickCount == 2)
            {
                // A second click goes on to the next one in the same place.
                var here = Order().Reverse().Where(i => _model.Design.Blocks[i].Contains(at)).ToList();
                _model.SelectedIndex = here[(here.IndexOf(_model.SelectedIndex) + 1) % here.Count];
            }
            _drag = (_model.Block, at, default, new object());
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_model is null || _drag is not var (block, from, handle, merge)) return;
        var to = FromScreen(e.GetPosition(this));
        if (handle == default)
        {
            // The corner goes to the grid, so that blocks of any size can touch exactly.
            var corner = block.Position + to - from - block.Size / 2;
            var position = Snap(corner) + block.Size / 2;
            _model.ChangeBlock(b => b with { Position = position }, merge);
            return;
        }
        // The opposite side stays where it is.
        var anchor = HandleAt(block, -handle);
        var reach = (block with { Position = anchor }).FromBuilding(to) * handle;
        var size = new Vector2(handle.X == 0 ? block.Size.X : Math.Clamp(Snap(reach).X, Step, 1000), handle.Y == 0 ? block.Size.Y : Math.Clamp(Snap(reach).Y, Step, 1000));
        var middle = (block with { Position = anchor }).ToBuilding(handle * size / 2);
        _model.ChangeBlock(b => b with { Size = size, Position = middle }, merge);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_model is null) return;
        var move = e.Key switch { Key.Left => new Vector2(-Step, 0), Key.Right => new(Step, 0), Key.Up => new(0, Step), Key.Down => new(0, -Step), _ => default };
        if (move != default) _model.ChangeBlock(b => b with { Position = b.Position + move }, "keys");
        else if (e.Key == Key.Delete && _model.DeleteBlockCommand.CanExecute(null)) _model.DeleteBlockCommand.Execute(null);
        else return;
        e.Handled = true;
    }

    private void EndDrag()
    {
        _drag = null;
        InvalidateVisual();
    }

    private static Vector2 Snap(Vector2 p) => new(MathF.Round(p.X / Step) * Step, MathF.Round(p.Y / Step) * Step);
    private static double Distance(Point a, Point b) => Point.Distance(a, b);
}
