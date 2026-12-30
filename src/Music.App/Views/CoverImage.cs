using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Music.App.Views;

/// <summary>표지를 화면 밖에서 읽어 Image 에 넣는다. 최근에 본 것만 기억한다.</summary>
public static class CoverImage
{
    const int Limit = 300;
    static readonly Dictionary<(string, int), LinkedListNode<((string, int) Key, BitmapSource Image)>> cache = [];
    static readonly LinkedList<((string, int) Key, BitmapSource Image)> recent = new();
    static readonly SemaphoreSlim readers = new(4);

    public static string Folder { get; set; } = "";

    public static readonly DependencyProperty FileProperty = DependencyProperty.RegisterAttached("File", typeof(string), typeof(CoverImage), new(null, Changed));
    public static string? GetFile(DependencyObject o) => (string?)o.GetValue(FileProperty);
    public static void SetFile(DependencyObject o, string? v) => o.SetValue(FileProperty, v);

    /// <summary>화면에 보일 크기</summary>
    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached("Size", typeof(int), typeof(CoverImage), new(160));
    public static int GetSize(DependencyObject o) => (int)o.GetValue(SizeProperty);
    public static void SetSize(DependencyObject o, int v) => o.SetValue(SizeProperty, v);

    static async void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var image = (Image)o;
        image.Source = null;
        if (e.NewValue is not string file) return;
        // XAML 에서 Size 가 File 뒤에 적혀 있어도 맞는 크기로 읽는다.
        await image.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.DataBind);
        if (GetFile(image) != file) return;
        int width = Math.Min(500, (int)Math.Ceiling(GetSize(image) * VisualTreeHelper.GetDpi(image).PixelsPerDip));
        var key = (file, width);
        if (cache.TryGetValue(key, out var hit))
        {
            recent.Remove(hit);
            recent.AddFirst(hit);
            image.Source = hit.Value.Image;
            return;
        }
        await readers.WaitAsync();
        BitmapSource? made = null;
        try { if (GetFile(image) == file) made = await Task.Run(() => Read(Path.Combine(Folder, file), width)); } // 빨리 넘기면 지나간 것은 읽지 않는다
        finally { readers.Release(); }
        if (made == null) return;
        if (!cache.ContainsKey(key))
        {
            cache[key] = recent.AddFirst((key, made));
            if (recent.Count > Limit) { cache.Remove(recent.Last!.Value.Key); recent.RemoveLast(); }
        }
        if (GetFile(image) == file) image.Source = made;
    }

    static BitmapSource? Read(string path, int width)
    {
        try
        {
            using var s = File.OpenRead(path);
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = width;
            b.StreamSource = s;
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException) { return null; }
    }
}
