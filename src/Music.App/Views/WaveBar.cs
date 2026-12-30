using System.Windows;
using System.Windows.Media;

namespace Music.App.Views;

/// <summary>곡의 소리 크기를 세로줄로 그리고, 지난 곳까지 색을 채운다. 파형이 없으면 가는 줄 하나를 그린다.</summary>
public sealed class WaveBar : FrameworkElement
{
    const double Bar = 3, Step = 4;

    static DependencyProperty Make<T>(string name) => DependencyProperty.Register(name, typeof(T), typeof(WaveBar), new FrameworkPropertyMetadata(default(T), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty WaveProperty = Make<IReadOnlyList<byte>>(nameof(Wave)), ValueProperty = Make<double>(nameof(Value)), MaximumProperty = Make<double>(nameof(Maximum)), PlayedProperty = Make<Brush>(nameof(Played)), RestProperty = Make<Brush>(nameof(Rest));
    /// <summary>배열로 선언하면 XAML 템플릿에 넣을 수 없다.</summary>
    public IReadOnlyList<byte>? Wave { get => (IReadOnlyList<byte>?)GetValue(WaveProperty); set => SetValue(WaveProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public Brush? Played { get => (Brush?)GetValue(PlayedProperty); set => SetValue(PlayedProperty, value); }
    public Brush? Rest { get => (Brush?)GetValue(RestProperty); set => SetValue(RestProperty, value); }

    /// <summary>칸을 줄 수에 맞춰 합친다. 한 줄에 든 칸 가운데 가장 큰 값을 쓴다.</summary>
    public static double[] Fit(IReadOnlyList<byte> wave, int bars)
    {
        var r = new double[bars];
        for (int i = 0; i < bars; i++)
        {
            int from = (int)((long)i * wave.Count / bars), to = Math.Max(from + 1, (int)((long)(i + 1) * wave.Count / bars));
            for (int k = from; k < to; k++) r[i] = Math.Max(r[i], wave[k] / 255.0);
        }
        return r;
    }

    protected override void OnRender(DrawingContext g)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        if (w < Step || h <= 0) return;
        double at = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) * w : 0;
        if (Wave is not { Count: > 0 } wave)
        {
            g.DrawRoundedRectangle(Rest, null, new(0, h / 2 - 2, w, 4), 2, 2);
            if (at > 0) g.DrawRoundedRectangle(Played, null, new(0, h / 2 - 2, at, 4), 2, 2);
            return;
        }
        var bars = Fit(wave, (int)((w + Step - Bar) / Step));
        void Draw(Brush? fill)
        {
            for (int i = 0; i < bars.Length; i++)
            {
                double y = Math.Max(2, bars[i] * h);
                g.DrawRectangle(fill, null, new(i * Step, (h - y) / 2, Bar, y));
            }
        }
        // 지금 위치가 줄 가운데에 걸려도 정확히 거기까지 칠한다.
        g.PushClip(new RectangleGeometry(new(at, 0, w - at, h))); Draw(Rest); g.Pop();
        g.PushClip(new RectangleGeometry(new(0, 0, at, h))); Draw(Played); g.Pop();
    }
}
