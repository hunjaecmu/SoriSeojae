using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Music.Core.Library;

/// <summary>표지를 작게 줄여 모아 둔다. 같은 그림은 한 번만 저장한다.</summary>
sealed class Covers(string folder)
{
    const int Size = 500;
    static readonly string[] names = ["cover", "folder", "front", "albumart", "albumartsmall"];

    /// <summary>쓸 수 있는 첫 그림을 저장하고 파일 이름을 돌려준다.</summary>
    /// <param name="folderImage">이 폴더에 다른 앨범의 곡이 없을 때만 true</param>
    public string? Make(IReadOnlyList<string> tracks, bool folderImage)
    {
        foreach (var t in tracks.Take(3))
            if (Try(() => TagReader.ReadPicture(t)) is { } a) return a;
        if (folderImage && tracks.Count > 0)
            foreach (var f in FolderImages(Path.GetDirectoryName(tracks[0])!))
                if (Try(() => File.ReadAllBytes(f)) is { } b) return b;
        return null;
    }

    static IEnumerable<string> FolderImages(string dir)
    {
        string[] all;
        try { all = Directory.GetFiles(dir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp").ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        string Name(string f) => Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
        return names.SelectMany(n => all.Where(f => Name(f) == n))
            .Concat(all.Where(f => Name(f).Contains("front") || Name(f).Contains("cover") || Name(f).Contains("folder") || Name(f).EndsWith("_large")))
            .Concat(all.Length == 1 ? all : []).Distinct();
    }

    string? Try(Func<byte[]?> read)
    {
        try
        {
            if (read() is not { Length: > 0 } data) return null;
            string name = Convert.ToHexStringLower(SHA1.HashData(data)) + ".jpg", path = Path.Combine(folder, name);
            if (File.Exists(path)) return name;

            using var s = new MemoryStream(data);
            var head = BitmapDecoder.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            bool wide = head.PixelWidth >= head.PixelHeight, shrink = Math.Max(head.PixelWidth, head.PixelHeight) > Size;
            s.Position = 0;
            var small = new BitmapImage();
            small.BeginInit();
            small.CacheOption = BitmapCacheOption.OnLoad;
            small.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (shrink && wide) small.DecodePixelWidth = Size;
            else if (shrink) small.DecodePixelHeight = Size;
            small.StreamSource = s;
            small.EndInit();
            var jpeg = new JpegBitmapEncoder { QualityLevel = 88 };
            jpeg.Frames.Add(BitmapFrame.Create(small));
            string temp = path + "." + Guid.NewGuid().ToString("N");
            using (var o = File.Create(temp)) jpeg.Save(o);
            File.Move(temp, path, true);
            return name;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; } // 망가진 그림은 없는 것으로 보고 다음 후보로
    }

    /// <summary>아무 앨범도 쓰지 않는 축소본을 지운다.</summary>
    public void Clean(HashSet<string> used)
    {
        foreach (var f in Directory.GetFiles(folder, "*.jpg"))
            if (!used.Contains(Path.GetFileName(f)))
                try { File.Delete(f); } catch (IOException) { /* 화면에서 쓰는 중이면 다음에 */ }
    }
}
