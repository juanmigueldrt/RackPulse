using RackPulse.Core.Canvas;

namespace RackPulse.Tests;

public class PinLayoutEngineTests
{
    private const double LabelW = 33;
    private const double LabelH = 12;

    private static PinLayoutItem Pin(string key, double x, double y, double? fixedAngle = null, double labelW = LabelW) =>
        new(key, x, y, labelW, labelW > 0 ? LabelH : 0, fixedAngle);

    /// <summary>Comprobación independiente del motor: cabezas, puntas y etiquetas de dos chinchetas no se pisan.</summary>
    private static bool Overlap(PinLayoutItem a, PinPlacement pa, PinLayoutItem b, PinPlacement pb)
    {
        var (ax, ay) = PinLayoutEngine.HeadCenter(a.TipX, a.TipY, pa.AngleDeg);
        var (bx, by) = PinLayoutEngine.HeadCenter(b.TipX, b.TipY, pb.AngleDeg);
        const double r = PinLayoutEngine.PinWidth / 2;
        if (Math.Sqrt(((ax - bx) * (ax - bx)) + ((ay - by) * (ay - by))) < (2 * r) - 0.6)
        {
            return true;
        }

        static bool CircleRect(double cx, double cy, PinRect rect)
        {
            var dx = cx - Math.Clamp(cx, rect.X, rect.Right);
            var dy = cy - Math.Clamp(cy, rect.Y, rect.Bottom);
            return Math.Sqrt((dx * dx) + (dy * dy)) < r - 0.6;
        }

        if (pa.Label is { } la && CircleRect(bx, by, la))
        {
            return true;
        }

        if (pb.Label is { } lb && CircleRect(ax, ay, lb))
        {
            return true;
        }

        return pa.Label is { } ra && pb.Label is { } rb
            && ra.X < rb.Right - 0.6 && rb.X < ra.Right - 0.6 && ra.Y < rb.Bottom - 0.6 && rb.Y < ra.Bottom - 0.6;
    }

    private static void AssertNoOverlaps(IReadOnlyList<PinLayoutItem> items, IReadOnlyDictionary<string, PinPlacement> layout)
    {
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                Assert.False(
                    Overlap(items[i], layout[items[i].Key], items[j], layout[items[j].Key]),
                    $"{items[i].Key} y {items[j].Key} se pisan");
            }
        }
    }

    [Fact]
    public void Isolated_pins_keep_the_head_up_and_the_label_below()
    {
        var items = new[] { Pin("a", 0, 0), Pin("b", 500, 500) };

        var layout = PinLayoutEngine.Arrange(items);

        Assert.All(layout.Values, p =>
        {
            Assert.Equal(0, p.AngleDeg);
            Assert.Equal(PinLabelSlot.Below, p.Slot);
            Assert.NotNull(p.Label);
        });
        Assert.Equal(2, layout["a"].Label!.Value.Y);
    }

    [Fact]
    public void Dense_grid_gets_one_common_rotation_without_overlaps_and_keeps_every_label()
    {
        // La planta de demostración: rosetas en rejilla de 40 × 39 px, donde la etiqueta de una fila pisaba la cabeza de la siguiente.
        var items = new List<PinLayoutItem>();
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 5; col++)
            {
                items.Add(Pin($"r{row}c{col}", 100 + (col * 40), 100 + (row * 39)));
            }
        }

        var layout = PinLayoutEngine.Arrange(items);

        AssertNoOverlaps(items, layout);
        Assert.All(layout.Values, p => Assert.NotNull(p.Label));
        Assert.Single(layout.Values.Select(p => (p.AngleDeg, p.Slot)).Distinct());
    }

    [Fact]
    public void Grid_too_dense_for_every_label_stays_tidy_and_hides_only_the_labels_that_do_not_fit()
    {
        // Rejilla de 32 px: las chinchetas caben, pero las etiquetas (33 px) no caben todas.
        var items = new List<PinLayoutItem>();
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 5; col++)
            {
                items.Add(Pin($"r{row}c{col}", 100 + (col * 32), 100 + (row * 32)));
            }
        }

        var layout = PinLayoutEngine.Arrange(items);

        AssertNoOverlaps(items, layout);
        Assert.Single(layout.Values.Select(p => p.AngleDeg).Distinct());
        Assert.Contains(layout.Values, p => p.Label is not null);
        Assert.Contains(layout.Values, p => p.Slot == PinLabelSlot.Hidden);
    }
    [Fact]
    public void Pins_on_the_same_point_fan_out_around_the_shared_tip()
    {
        var items = new[] { Pin("a", 50, 50, labelW: 0), Pin("b", 50, 50, labelW: 0), Pin("c", 50, 50, labelW: 0) };

        var layout = PinLayoutEngine.Arrange(items);

        AssertNoOverlaps(items, layout);
        Assert.Equal(3, layout.Values.Select(p => p.AngleDeg).Distinct().Count());
    }

    [Fact]
    public void Side_by_side_pins_closer_than_a_head_do_not_overlap()
    {
        var items = new[] { Pin("a", 0, 0), Pin("b", 8, 0), Pin("c", 16, 0) };

        var layout = PinLayoutEngine.Arrange(items);

        AssertNoOverlaps(items, layout);
    }

    [Fact]
    public void Fixed_angle_is_respected_and_neighbours_move_instead()
    {
        var items = new[] { Pin("rack", 0, 0, fixedAngle: 90, labelW: 0), Pin("outlet", 19, 19) };

        var layout = PinLayoutEngine.Arrange(items);

        Assert.Equal(90, layout["rack"].AngleDeg);
        AssertNoOverlaps(items, layout);
    }

    [Fact]
    public void Result_is_deterministic_and_ignores_non_finite_positions()
    {
        var items = new[] { Pin("a", 0, 0), Pin("b", 6, 3), Pin("nan", double.NaN, 0) };

        var first = PinLayoutEngine.Arrange(items);
        var second = PinLayoutEngine.Arrange(items);

        Assert.False(first.ContainsKey("nan"));
        Assert.Equal(first["a"], second["a"]);
        Assert.Equal(first["b"], second["b"]);
    }

    [Fact]
    public void Tip_never_moves_whatever_the_rotation()
    {
        foreach (var angle in new double[] { 0, 45, 90, 180, 270 })
        {
            var box = PinLayoutEngine.BodyBox(10, 20, angle);
            Assert.InRange(10, box.X - 0.001, box.Right + 0.001);
            Assert.InRange(20, box.Y - 0.001, box.Bottom + 0.001);
        }
    }
}
