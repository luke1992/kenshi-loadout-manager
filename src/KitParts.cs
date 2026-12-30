using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;

namespace LoadoutManager;

/// <summary>
/// What the mod's screens in the Meitou interface draw alike.
/// </summary>
static class KitParts
{
    /// <summary>
    /// The part of a list's well its rows are in.
    /// </summary>
    public static UiRect Inner(UiRect well, float s) =>
        new(well.X + 6f * s, well.Y + 6f * s, well.Width - 20f * s, MathF.Max(0, well.Height - 12f * s));

    /// <summary>
    /// Draws the rows of a scrolled list that show; one partly out of it takes the pointer only inside. <paramref name="place"/> moves a row from
    /// its place in the list.
    /// </summary>
    public static void DrawList(KitCanvas canvas, ulong scrollId, UiRect well, int count, float height, float gap, float s, Action<int, UiRect> draw,
        Func<int, UiRect, UiRect>? place = null)
    {
        var inner = Inner(well, s);
        float content = count * (height + gap);
        float scroll = canvas.Input.Scroll(scrollId, well, content, viewHeight: inner.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(inner);
        bool blocked = canvas.Input.BlockedByWindow;
        canvas.Input.BlockedByWindow |= !inner.Contains(canvas.Input.Pointer.X, canvas.Input.Pointer.Y);
        for (int i = 0; i < count; i++)
        {
            var row = new UiRect(inner.X, inner.Y + i * (height + gap) - scroll, inner.Width, height);
            if (place is not null) row = place(i, row);
            if (row.Y + row.Height >= inner.Y && row.Y <= inner.Y + inner.Height) draw(i, row);
        }

        canvas.Input.BlockedByWindow = blocked;
        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, well, content, inner.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// Draws a line of text in the middle of <paramref name="r"/>'s height, cut where it does not fit.
    /// </summary>
    public static void DrawText(KitCanvas canvas, string text, UiRect r, float inset, float size, Vector4 colour) =>
        canvas.Renderer.DrawText(canvas.Renderer.FitText(text, MathF.Max(0, r.Width - inset), size), r.X + inset,
            r.Y + (r.Height - canvas.Renderer.LineHeight(size)) * 0.5f, size, colour);
}
