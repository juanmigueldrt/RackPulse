namespace RackPulse.Core.Canvas;

/// <summary>Rectángulo en coordenadas del plano.</summary>
/// <param name="X">Borde izquierdo.</param>
/// <param name="Y">Borde superior.</param>
/// <param name="Width">Ancho.</param>
/// <param name="Height">Alto.</param>
public readonly record struct PinRect(double X, double Y, double Width, double Height)
{
    /// <summary>Borde derecho.</summary>
    public double Right => X + Width;

    /// <summary>Borde inferior.</summary>
    public double Bottom => Y + Height;

    /// <summary>Centro horizontal.</summary>
    public double CenterX => X + (Width / 2);

    /// <summary>Centro vertical.</summary>
    public double CenterY => Y + (Height / 2);
}

/// <summary>Dónde va la etiqueta respecto a la chincheta.</summary>
public enum PinLabelSlot
{
    /// <summary>Debajo (posición habitual).</summary>
    Below,

    /// <summary>Encima.</summary>
    Above,

    /// <summary>A la derecha.</summary>
    Right,

    /// <summary>A la izquierda.</summary>
    Left,

    /// <summary>Oculta: no cabe sin pisar a otra chincheta.</summary>
    Hidden,
}

/// <summary>Chincheta que hay que encuadrar.</summary>
/// <param name="Key">Clave única (la devuelve el resultado).</param>
/// <param name="TipX">X de la punta (la coordenada real del dispositivo).</param>
/// <param name="TipY">Y de la punta.</param>
/// <param name="LabelWidth">Ancho de la etiqueta; 0 si no lleva.</param>
/// <param name="LabelHeight">Alto de la etiqueta.</param>
/// <param name="FixedAngleDeg">Giro impuesto (p. ej. el del rack), o nulo si el encuadre puede girarla.</param>
public sealed record PinLayoutItem(string Key, double TipX, double TipY, double LabelWidth, double LabelHeight, double? FixedAngleDeg = null);

/// <summary>Resultado del encuadre de una chincheta.</summary>
/// <param name="AngleDeg">Giro alrededor de la punta: 0 = cabeza arriba, 90 = cabeza a la derecha.</param>
/// <param name="Slot">Posición de la etiqueta.</param>
/// <param name="Label">Hueco de la etiqueta, o nulo si va oculta o no lleva.</param>
public readonly record struct PinPlacement(double AngleDeg, PinLabelSlot Slot, PinRect? Label);

/// <summary>
/// Encuadre de chinchetas: gira cada una alrededor de su punta y recoloca su etiqueta para que las vecinas no se
/// solapen ni se pisen. La punta nunca se mueve. Un grupo de chinchetas cercanas recibe, si existe, un mismo giro
/// y una misma posición de etiqueta (queda ordenado); si ninguna combinación común las separa, se ajusta una a una.
/// Sin dependencias de interfaz: es determinista y se prueba con tests.
/// </summary>
public static class PinLayoutEngine
{
    /// <summary>Ancho de la chincheta (diámetro de la cabeza).</summary>
    public const double PinWidth = 20;

    /// <summary>Alto de la chincheta, de la punta a lo alto de la cabeza.</summary>
    public const double PinHeight = 29;

    /// <summary>Separación entre la chincheta y su etiqueta.</summary>
    public const double LabelGap = 2;

    private const double HeadRadius = PinWidth / 2;
    private const double HeadOffset = PinHeight - HeadRadius;
    private const double Tolerance = 0.5;
    private const int GreedyPasses = 3;

    private static readonly double[] Angles = [0, 90, 270, 180, 45, 315, 135, 225];
    private static readonly PinLabelSlot[] Slots = [PinLabelSlot.Below, PinLabelSlot.Above, PinLabelSlot.Right, PinLabelSlot.Left];

    /// <summary>Centro de la cabeza de una chincheta girada.</summary>
    /// <param name="tipX">X de la punta.</param>
    /// <param name="tipY">Y de la punta.</param>
    /// <param name="angleDeg">Giro.</param>
    /// <returns>El centro de la cabeza.</returns>
    public static (double X, double Y) HeadCenter(double tipX, double tipY, double angleDeg)
    {
        var rad = angleDeg * Math.PI / 180;
        return (tipX + (HeadOffset * Math.Sin(rad)), tipY - (HeadOffset * Math.Cos(rad)));
    }

    /// <summary>Caja que ocupa la chincheta girada (cabeza y punta).</summary>
    /// <param name="tipX">X de la punta.</param>
    /// <param name="tipY">Y de la punta.</param>
    /// <param name="angleDeg">Giro.</param>
    /// <returns>La caja envolvente.</returns>
    public static PinRect BodyBox(double tipX, double tipY, double angleDeg)
    {
        var (cx, cy) = HeadCenter(tipX, tipY, angleDeg);
        var left = Math.Min(cx - HeadRadius, tipX);
        var top = Math.Min(cy - HeadRadius, tipY);
        var right = Math.Max(cx + HeadRadius, tipX);
        var bottom = Math.Max(cy + HeadRadius, tipY);
        return new PinRect(left, top, right - left, bottom - top);
    }

    /// <summary>Hueco de la etiqueta para un giro y una posición.</summary>
    /// <param name="item">Chincheta.</param>
    /// <param name="angleDeg">Giro.</param>
    /// <param name="slot">Posición de la etiqueta.</param>
    /// <returns>El hueco, o nulo si no lleva etiqueta o va oculta.</returns>
    public static PinRect? LabelBox(PinLayoutItem item, double angleDeg, PinLabelSlot slot)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (slot == PinLabelSlot.Hidden || !(item.LabelWidth > 0) || !(item.LabelHeight > 0))
        {
            return null;
        }

        var body = BodyBox(item.TipX, item.TipY, angleDeg);
        var w = item.LabelWidth;
        var h = item.LabelHeight;
        return slot switch
        {
            PinLabelSlot.Above => new PinRect(body.CenterX - (w / 2), body.Y - LabelGap - h, w, h),
            PinLabelSlot.Right => new PinRect(body.Right + LabelGap, body.CenterY - (h / 2), w, h),
            PinLabelSlot.Left => new PinRect(body.X - LabelGap - w, body.CenterY - (h / 2), w, h),
            _ => new PinRect(body.CenterX - (w / 2), body.Bottom + LabelGap, w, h),
        };
    }

    /// <summary>Encuadra las chinchetas.</summary>
    /// <param name="items">Chinchetas (claves únicas). Las posiciones no finitas se ignoran.</param>
    /// <returns>Giro y etiqueta de cada chincheta, por clave.</returns>
    public static IReadOnlyDictionary<string, PinPlacement> Arrange(IReadOnlyList<PinLayoutItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var result = new Dictionary<string, PinPlacement>(items.Count, StringComparer.Ordinal);
        var valid = items.Where(i => double.IsFinite(i.TipX) && double.IsFinite(i.TipY)).ToArray();
        if (valid.Length == 0)
        {
            return result;
        }

        var maxLabel = valid.Max(i => double.IsFinite(i.LabelWidth) ? Math.Max(0, i.LabelWidth) : 0);
        var reach = 2 * (PinHeight + LabelGap + maxLabel);
        var neighbours = BuildNeighbours(valid, reach);
        var state = new Shape[valid.Length];
        for (var i = 0; i < valid.Length; i++)
        {
            state[i] = Shape.Of(valid[i], valid[i].FixedAngleDeg ?? 0, PinLabelSlot.Below);
        }

        foreach (var cluster in Clusters(valid.Length, neighbours))
        {
            if (Collisions(cluster, state, neighbours) > 0)
            {
                ArrangeCluster(cluster, valid, state, neighbours);
            }
        }

        for (var i = 0; i < valid.Length; i++)
        {
            result[valid[i].Key] = new PinPlacement(state[i].AngleDeg, state[i].Label is null ? PinLabelSlot.Hidden : state[i].Slot, state[i].Label);
        }

        return result;
    }

    private static void ArrangeCluster(int[] cluster, PinLayoutItem[] items, Shape[] state, List<int>[] neighbours)
    {
        // 1) Un mismo giro y una misma posición de etiqueta para todo el grupo: es lo más ordenado. Manda que las
        //    chinchetas no se monten; a igualdad, la combinación con menos etiquetas pisadas.
        var best = (Body: BodyCollisions(cluster, state, neighbours), Total: Collisions(cluster, state, neighbours));
        var bestStyle = (Angle: 0.0, Slot: PinLabelSlot.Below);

        // Copia única: cada combinación sobrescribe solo las chinchetas del grupo.
        var candidate = (Shape[])state.Clone();
        foreach (var angle in Angles)
        {
            foreach (var slot in Slots)
            {
                foreach (var i in cluster)
                {
                    candidate[i] = Shape.Of(items[i], items[i].FixedAngleDeg ?? angle, slot);
                }

                var score = (Body: BodyCollisions(cluster, candidate, neighbours), Total: Collisions(cluster, candidate, neighbours));
                if (score.Body < best.Body || (score.Body == best.Body && score.Total < best.Total))
                {
                    best = score;
                    bestStyle = (angle, slot);
                }

                if (best.Total == 0)
                {
                    break;
                }
            }

            if (best.Total == 0)
            {
                break;
            }
        }

        foreach (var i in cluster)
        {
            state[i] = Shape.Of(items[i], items[i].FixedAngleDeg ?? bestStyle.Angle, bestStyle.Slot);
        }

        if (best.Total == 0)
        {
            return;
        }

        // 2) Solo se giran, una a una, las chinchetas que aún se montan sobre otra: el resto conserva la rejilla.
        for (var pass = 0; best.Body > 0 && pass < GreedyPasses; pass++)
        {
            var changed = false;
            foreach (var i in cluster)
            {
                if (items[i].FixedAngleDeg is not null)
                {
                    continue;
                }

                var current = BodyCollisionsOf(i, state[i], state, neighbours[i]);
                if (current == 0)
                {
                    continue;
                }

                var chosen = state[i];
                foreach (var angle in Angles)
                {
                    var option = Shape.Of(items[i], angle, state[i].Slot);
                    var count = BodyCollisionsOf(i, option, state, neighbours[i]);
                    if (count < current)
                    {
                        current = count;
                        chosen = option;
                    }
                }

                if (!chosen.Equals(state[i]))
                {
                    state[i] = chosen;
                    changed = true;
                }
            }

            if (!changed)
            {
                break;
            }
        }

        // 3) Etiquetas, en orden: cada una toma el primer hueco libre (empezando por el común del grupo); si no
        //    cabe en ninguno se oculta, y la capa la muestra al señalar o seleccionar la chincheta.
        foreach (var i in cluster)
        {
            state[i] = state[i] with { Label = null };
        }

        foreach (var i in cluster)
        {
            var placed = false;
            foreach (var slot in Slots.OrderBy(s => s == bestStyle.Slot ? 0 : 1))
            {
                if (LabelBox(items[i], state[i].AngleDeg, slot) is not { } box)
                {
                    break;
                }

                state[i] = state[i] with { Slot = slot, Label = box };
                if (!LabelCollides(i, state, neighbours[i]))
                {
                    placed = true;
                    break;
                }
            }

            if (!placed)
            {
                state[i] = state[i] with { Slot = PinLabelSlot.Hidden, Label = null };
            }
        }
    }

    private static int BodyCollisions(int[] cluster, Shape[] state, List<int>[] neighbours)
    {
        var total = 0;
        foreach (var i in cluster)
        {
            foreach (var j in neighbours[i])
            {
                if (j > i && BodyCollide(state[i], state[j]))
                {
                    total++;
                }
            }
        }

        return total;
    }

    private static int BodyCollisionsOf(int index, Shape shape, Shape[] state, List<int> neighbours)
    {
        var total = 0;
        foreach (var j in neighbours)
        {
            if (j != index && BodyCollide(shape, state[j]))
            {
                total++;
            }
        }

        return total;
    }
    private static int Collisions(int[] cluster, Shape[] state, List<int>[] neighbours)
    {
        var total = 0;
        foreach (var i in cluster)
        {
            foreach (var j in neighbours[i])
            {
                if (j > i && Collide(state[i], state[j]))
                {
                    total++;
                }
            }
        }

        return total;
    }

    private static bool LabelCollides(int index, Shape[] state, List<int> neighbours)
    {
        var label = state[index].Label!.Value;
        foreach (var j in neighbours)
        {
            if (j == index)
            {
                continue;
            }

            var other = state[j];
            if (CircleRect(other.HeadX, other.HeadY, label)
                || Contains(label, other.TipX, other.TipY)
                || (other.Label is { } otherLabel && RectRect(label, otherLabel)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameTip(Shape a, Shape b) =>
        Math.Abs(a.TipX - b.TipX) < Tolerance && Math.Abs(a.TipY - b.TipY) < Tolerance;

    /// <summary>Las chinchetas se montan: cabezas solapadas, o una cabeza tapa la punta (la coordenada real) de la otra.</summary>
    private static bool BodyCollide(Shape a, Shape b)
    {
        var dx = a.HeadX - b.HeadX;
        var dy = a.HeadY - b.HeadY;
        var minDistance = (2 * HeadRadius) - Tolerance;
        if ((dx * dx) + (dy * dy) < minDistance * minDistance)
        {
            return true;
        }

        return !SameTip(a, b) && (CircleContains(a.HeadX, a.HeadY, b.TipX, b.TipY) || CircleContains(b.HeadX, b.HeadY, a.TipX, a.TipY));
    }

    private static bool Collide(Shape a, Shape b)
    {
        if (BodyCollide(a, b))
        {
            return true;
        }

        var sameTip = SameTip(a, b);

        if (a.Label is { } la && (CircleRect(b.HeadX, b.HeadY, la) || (!sameTip && Contains(la, b.TipX, b.TipY))))
        {
            return true;
        }

        if (b.Label is { } lb && (CircleRect(a.HeadX, a.HeadY, lb) || (!sameTip && Contains(lb, a.TipX, a.TipY))))
        {
            return true;
        }

        return a.Label is { } ra && b.Label is { } rb && RectRect(ra, rb);
    }

    private static bool CircleContains(double cx, double cy, double x, double y)
    {
        var dx = cx - x;
        var dy = cy - y;
        var r = HeadRadius - Tolerance;
        return (dx * dx) + (dy * dy) < r * r;
    }

    private static bool CircleRect(double cx, double cy, PinRect rect)
    {
        var nx = Math.Clamp(cx, rect.X, rect.Right);
        var ny = Math.Clamp(cy, rect.Y, rect.Bottom);
        var dx = cx - nx;
        var dy = cy - ny;
        var r = HeadRadius - Tolerance;
        return (dx * dx) + (dy * dy) < r * r;
    }

    private static bool RectRect(PinRect a, PinRect b) =>
        a.X < b.Right - Tolerance && b.X < a.Right - Tolerance && a.Y < b.Bottom - Tolerance && b.Y < a.Bottom - Tolerance;

    private static bool Contains(PinRect rect, double x, double y) =>
        x > rect.X + Tolerance && x < rect.Right - Tolerance && y > rect.Y + Tolerance && y < rect.Bottom - Tolerance;

    /// <summary>Vecinas de cada chincheta: las que están lo bastante cerca como para poder pisarse.</summary>
    private static List<int>[] BuildNeighbours(PinLayoutItem[] items, double reach)
    {
        var cell = Math.Max(reach, 1);
        var grid = new Dictionary<(long, long), List<int>>();
        for (var i = 0; i < items.Length; i++)
        {
            var key = ((long)Math.Floor(items[i].TipX / cell), (long)Math.Floor(items[i].TipY / cell));
            if (!grid.TryGetValue(key, out var bucket))
            {
                grid[key] = bucket = [];
            }

            bucket.Add(i);
        }

        var neighbours = new List<int>[items.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var list = neighbours[i] = [];
            var cx = (long)Math.Floor(items[i].TipX / cell);
            var cy = (long)Math.Floor(items[i].TipY / cell);
            for (var gx = cx - 1; gx <= cx + 1; gx++)
            {
                for (var gy = cy - 1; gy <= cy + 1; gy++)
                {
                    if (!grid.TryGetValue((gx, gy), out var bucket))
                    {
                        continue;
                    }

                    foreach (var j in bucket)
                    {
                        if (j != i && Math.Abs(items[i].TipX - items[j].TipX) <= reach && Math.Abs(items[i].TipY - items[j].TipY) <= reach)
                        {
                            list.Add(j);
                        }
                    }
                }
            }
        }

        return neighbours;
    }

    /// <summary>Grupos de chinchetas conectadas por vecindad.</summary>
    private static List<int[]> Clusters(int count, List<int>[] neighbours)
    {
        var seen = new bool[count];
        var clusters = new List<int[]>();
        var stack = new Stack<int>();
        for (var start = 0; start < count; start++)
        {
            if (seen[start])
            {
                continue;
            }

            var members = new List<int>();
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                members.Add(i);
                foreach (var j in neighbours[i])
                {
                    if (!seen[j])
                    {
                        seen[j] = true;
                        stack.Push(j);
                    }
                }
            }

            members.Sort();
            clusters.Add([.. members]);
        }

        return clusters;
    }

    private readonly record struct Shape(double TipX, double TipY, double AngleDeg, double HeadX, double HeadY, PinLabelSlot Slot, PinRect? Label)
    {
        public static Shape Of(PinLayoutItem item, double angleDeg, PinLabelSlot slot)
        {
            var (hx, hy) = HeadCenter(item.TipX, item.TipY, angleDeg);
            return new Shape(item.TipX, item.TipY, angleDeg, hx, hy, slot, LabelBox(item, angleDeg, slot));
        }
    }
}
