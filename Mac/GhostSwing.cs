using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace CIE;

internal sealed class GhostSwing : Control
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly System.Diagnostics.Stopwatch time = new();
    private static readonly Pen Wood = new(Brush.Parse("#745767"), 4);
    private static readonly Pen Rope = new(Brush.Parse("#9A7DAB"), 1.3);
    private static readonly IBrush Blush = Brush.Parse("#ECA8CA");
    public GhostSwing()
    {
        Width = 130; Height = 68;
        timer.Tick += (_, _) => InvalidateVisual();
        AttachedToVisualTree += (_, _) => { time.Start(); timer.Start(); };
        DetachedFromVisualTree += (_, _) => { time.Stop(); timer.Stop(); };
    }
    public override void Render(DrawingContext g)
    {
        base.Render(g);
        g.DrawLine(Wood, new(12,64), new(36,28)); g.DrawLine(Wood,new(36,28),new(65,10));
        g.DrawLine(Wood,new(65,10),new(110,5)); g.DrawLine(Wood,new(36,28),new(18,12));
        foreach (var p in new Point[]{new(15,10),new(24,16),new(51,16),new(60,7),new(73,8),new(103,5),new(113,7)})
            g.DrawEllipse(Blush,null,p,5,3);
        using (g.PushTransform(Matrix.CreateTranslation(-86,-9) * Matrix.CreateRotation(Math.Sin(time.Elapsed.TotalSeconds*2)*.2) * Matrix.CreateTranslation(86,9)))
        {
            g.DrawLine(Rope,new(76,9),new(76,49));g.DrawLine(Rope,new(96,7),new(96,49));
            g.DrawLine(Wood,new(73,49),new(99,49));
            g.DrawEllipse(Brushes.White,Rope,new(86,37),10,12);
            foreach(double x in new[]{82d,90d})g.DrawEllipse(Brushes.Black,null,new(x,35),1.2,2);
        }
    }
}
