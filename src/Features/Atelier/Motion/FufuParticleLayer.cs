using System.Windows;
using System.Windows.Media;

namespace PrismShelf.Atelier.Motion;

/// <summary>粒子爆发主题类型。</summary>
public enum FufuBurstKind
{
    Sparkle,
    Follow,
    Like,
    Unfollow,
}

/// <summary>
/// 窗口级无阻塞 <see cref="DrawingVisual"/> 辉光粒子层。
/// 使用固定对象池与冻结矢量几何实现 60fps 初音葱绿 / 樱粉 / 奶油金星光与音符爆发，空载 0% CPU。
/// </summary>
public sealed class FufuParticleLayer : FrameworkElement
{
    private const int MaxParticles = 128;
    private const int MaxRings = 16;

    private enum ParticleShape
    {
        Circle,
        Star,
        Heart,
        Note,
    }

    private struct Particle
    {
        public bool Active;
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Gravity;
        public double Size;
        public double Angle;
        public double Spin;
        public double Age;
        public double Life;
        public ParticleShape Shape;
        public Brush Brush;
    }

    private struct Ring
    {
        public bool Active;
        public double X;
        public double Y;
        public double StartRadius;
        public double EndRadius;
        public double StrokeWidth;
        public double Age;
        public double Life;
        public Color Color;
    }

    private static readonly Brush MintBrush = FreezeBrush(0x39, 0xC5, 0xBB);
    private static readonly Brush MintLightBrush = FreezeBrush(0x8C, 0xF0, 0xE8);
    private static readonly Brush PinkBrush = FreezeBrush(0xFB, 0x72, 0x99);
    private static readonly Brush BerryBrush = FreezeBrush(0xFF, 0x5C, 0x8A);
    private static readonly Brush GoldBrush = FreezeBrush(0xFF, 0xD1, 0x66);
    private static readonly Brush SoftGrayBrush = FreezeBrush(0xB8, 0xC6, 0xD8);
    private static readonly Brush SoftPinkBrush = FreezeBrush(0xE6, 0x9D, 0xB4);

    private static readonly Geometry StarGeo = BuildStarGeometry();
    private static readonly Geometry HeartGeo = BuildHeartGeometry();
    private static readonly Geometry NoteGeo = BuildNoteGeometry();

    private readonly VisualCollection visuals;
    private readonly DrawingVisual hostVisual = new();
    private readonly Particle[] particles = new Particle[MaxParticles];
    private readonly Ring[] rings = new Ring[MaxRings];
    private readonly Random rng = new();

    private bool isSubscribed;
    private TimeSpan lastRenderTime;
    private bool hasLastRenderTime;

    public FufuParticleLayer()
    {
        visuals = new VisualCollection(this) { hostVisual };
        IsHitTestVisible = false;
        Unloaded += (_, _) => Detach();
    }

    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];

    /// <summary>在窗口相对坐标 <paramref name="origin"/> 处发射指定类型的 Fufu 粒子特效。</summary>
    public void EmitBurst(Point origin, FufuBurstKind kind)
    {
        if (!SystemParameters.ClientAreaAnimation) return;

        switch (kind)
        {
            case FufuBurstKind.Follow:
            case FufuBurstKind.Like:
                SpawnRing(origin, 6, 36, 3.0, Color.FromRgb(0x39, 0xC5, 0xBB), 0.42);
                SpawnRing(origin, 4, 27, 2.2, Color.FromRgb(0xFB, 0x72, 0x99), 0.34);
                SpawnRadialParticles(origin, 12, speedMin: 78, speedMax: 168, gravity: 185, lifeMin: 0.42, lifeMax: 0.68, festive: true);
                break;

            case FufuBurstKind.Sparkle:
                SpawnRing(origin, 4, 24, 2.0, Color.FromRgb(0x39, 0xC5, 0xBB), 0.32);
                SpawnRadialParticles(origin, 7, speedMin: 56, speedMax: 122, gravity: 90, lifeMin: 0.32, lifeMax: 0.50, festive: false);
                break;

            case FufuBurstKind.Unfollow:
                SpawnFallParticles(origin, 5);
                break;
        }

        EnsureSubscribed();
    }

    private void SpawnRing(Point origin, double startR, double endR, double width, Color color, double life)
    {
        for (int i = 0; i < MaxRings; i++)
        {
            if (rings[i].Active) continue;
            rings[i] = new Ring
            {
                Active = true,
                X = origin.X,
                Y = origin.Y,
                StartRadius = startR,
                EndRadius = endR,
                StrokeWidth = width,
                Age = 0,
                Life = life,
                Color = color,
            };
            return;
        }
    }

    private void SpawnRadialParticles(
        Point origin,
        int count,
        double speedMin,
        double speedMax,
        double gravity,
        double lifeMin,
        double lifeMax,
        bool festive)
    {
        Brush[] palette = festive
            ? [PinkBrush, MintBrush, GoldBrush, BerryBrush, MintLightBrush]
            : [MintBrush, GoldBrush, MintLightBrush, PinkBrush];

        for (int k = 0; k < count; k++)
        {
            int slot = FindParticleSlot();
            if (slot < 0) return;

            double angle = (Math.PI * 2.0 * k / count) + ((rng.NextDouble() - 0.5) * 0.45);
            double speed = speedMin + (rng.NextDouble() * (speedMax - speedMin));
            ParticleShape shape = festive
                ? (k % 4) switch
                {
                    0 => ParticleShape.Star,
                    1 => ParticleShape.Note,
                    2 => ParticleShape.Heart,
                    _ => ParticleShape.Circle,
                }
                : (k % 2 == 0 ? ParticleShape.Star : ParticleShape.Circle);

            particles[slot] = new Particle
            {
                Active = true,
                X = origin.X,
                Y = origin.Y,
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed - (festive ? 28 : 10),
                Gravity = gravity,
                Size = shape == ParticleShape.Circle ? 3.2 + (rng.NextDouble() * 2.5) : 6.0 + (rng.NextDouble() * 3.8),
                Angle = (rng.NextDouble() - 0.5) * 40,
                Spin = (rng.NextDouble() - 0.5) * 180,
                Age = 0,
                Life = lifeMin + (rng.NextDouble() * (lifeMax - lifeMin)),
                Shape = shape,
                Brush = palette[k % palette.Length],
            };
        }
    }

    private void SpawnFallParticles(Point origin, int count)
    {
        for (int k = 0; k < count; k++)
        {
            int slot = FindParticleSlot();
            if (slot < 0) return;

            particles[slot] = new Particle
            {
                Active = true,
                X = origin.X + ((k - (count - 1) * 0.5) * 7.5),
                Y = origin.Y + ((rng.NextDouble() - 0.5) * 6),
                Vx = (rng.NextDouble() - 0.5) * 32,
                Vy = 12 + (rng.NextDouble() * 26),
                Gravity = 135,
                Size = 4.6 + (rng.NextDouble() * 2.0),
                Angle = rng.NextDouble() * 45,
                Spin = (rng.NextDouble() - 0.5) * 90,
                Age = 0,
                Life = 0.42 + (rng.NextDouble() * 0.14),
                Shape = ParticleShape.Star,
                Brush = k % 2 == 0 ? SoftPinkBrush : SoftGrayBrush,
            };
        }
    }

    private int FindParticleSlot()
    {
        for (int i = 0; i < MaxParticles; i++)
        {
            if (!particles[i].Active) return i;
        }
        return -1;
    }

    private void EnsureSubscribed()
    {
        if (isSubscribed) return;
        hasLastRenderTime = false;
        CompositionTarget.Rendering += OnRendering;
        isSubscribed = true;
    }

    private void Detach()
    {
        if (!isSubscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        isSubscribed = false;
        hasLastRenderTime = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args) return;
        if (!hasLastRenderTime)
        {
            lastRenderTime = args.RenderingTime;
            hasLastRenderTime = true;
            return;
        }

        double dt = (args.RenderingTime - lastRenderTime).TotalSeconds;
        lastRenderTime = args.RenderingTime;
        if (dt <= 0) return;
        if (dt > 0.05) dt = 0.016;

        bool anyActive = false;
        using (var dc = hostVisual.RenderOpen())
        {
            for (int i = 0; i < MaxRings; i++)
            {
                ref var r = ref rings[i];
                if (!r.Active) continue;
                r.Age += dt;
                if (r.Age >= r.Life)
                {
                    r.Active = false;
                    continue;
                }

                anyActive = true;
                double t = r.Age / r.Life;
                double eased = 1.0 - Math.Pow(1.0 - t, 3);
                double rad = r.StartRadius + ((r.EndRadius - r.StartRadius) * eased);
                double alpha = (1.0 - t) * 0.85;
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), r.Color.R, r.Color.G, r.Color.B)), r.StrokeWidth * (1.0 - (t * 0.65)));
                pen.Freeze();
                dc.DrawEllipse(null, pen, new Point(r.X, r.Y), rad, rad);
            }

            for (int i = 0; i < MaxParticles; i++)
            {
                ref var p = ref particles[i];
                if (!p.Active) continue;
                p.Age += dt;
                if (p.Age >= p.Life)
                {
                    p.Active = false;
                    continue;
                }

                anyActive = true;
                p.Vy += p.Gravity * dt;
                p.Vx *= Math.Pow(0.28, dt);
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Angle += p.Spin * dt;

                double t = p.Age / p.Life;
                double scale = t < 0.2 ? 0.5 + (t / 0.2 * 0.65) : 1.15 * (1.0 - ((t - 0.2) / 0.8 * 0.85));
                double alpha = t < 0.55 ? 1.0 : Math.Max(0, 1.0 - ((t - 0.55) / 0.45));

                dc.PushOpacity(alpha);
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new RotateTransform(p.Angle));
                dc.PushTransform(new ScaleTransform(scale, scale));

                switch (p.Shape)
                {
                    case ParticleShape.Circle:
                        dc.DrawEllipse(p.Brush, null, new Point(0, 0), p.Size, p.Size);
                        break;
                    case ParticleShape.Star:
                        double sc = p.Size / 10.0;
                        dc.PushTransform(new ScaleTransform(sc, sc));
                        dc.DrawGeometry(p.Brush, null, StarGeo);
                        dc.Pop();
                        break;
                    case ParticleShape.Heart:
                        double hs = p.Size / 9.5;
                        dc.PushTransform(new ScaleTransform(hs, hs));
                        dc.DrawGeometry(p.Brush, null, HeartGeo);
                        dc.Pop();
                        break;
                    case ParticleShape.Note:
                        double ns = p.Size / 9.5;
                        dc.PushTransform(new ScaleTransform(ns, ns));
                        dc.DrawGeometry(p.Brush, null, NoteGeo);
                        dc.Pop();
                        break;
                }

                dc.Pop();
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
        }

        if (!anyActive)
        {
            Detach();
        }
    }

    private static Brush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Geometry BuildStarGeometry()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int k = 0; k < 8; k++)
            {
                double ang = (k * Math.PI / 4.0) - (Math.PI / 2.0);
                double rad = k % 2 == 0 ? 10.0 : 2.8;
                var pt = new Point(Math.Cos(ang) * rad, Math.Sin(ang) * rad);
                if (k == 0) ctx.BeginFigure(pt, true, true);
                else ctx.LineTo(pt, true, true);
            }
        }
        geo.Freeze();
        return geo;
    }

    private static Geometry BuildHeartGeometry()
    {
        var geo = Geometry.Parse("M 0,-4.5 C 4,-9.5 10,-6.5 9.5,-1 C 9,3.5 4,6.5 0,9.5 C -4,6.5 -9,3.5 -9.5,-1 C -10,-6.5 -4,-9.5 0,-4.5 Z");
        geo.Freeze();
        return geo;
    }

    private static Geometry BuildNoteGeometry()
    {
        var geo = Geometry.Parse("M -5,6.5 A 3.4,2.6 -18 1 0 1,5.5 L 1,-7.5 L 7.5,-4 L 6.5,-1.2 L 2.2,-3.2 L 2.2,5.5 Z");
        geo.Freeze();
        return geo;
    }
}
