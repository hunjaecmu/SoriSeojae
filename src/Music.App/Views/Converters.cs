using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Music.App.Models;

namespace Music.App.Views;

/// <summary>값이 있으면(참, 빈 문자열이 아님, 0개가 아님) 보인다. 인자로 "not" 을 주면 반대.</summary>
public sealed class Shown : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c)
    {
        bool on = v switch { null => false, bool b => b, string s => s.Length > 0, int i => i > 0, _ => true };
        return on != (p as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>참과 거짓을 뒤집는다. 두 단추 가운데 하나를 고르는 자리에 쓴다.</summary>
public sealed class Not : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) => v is not true;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => v is not true;
}

/// <summary>개수에 비례하는 열 너비</summary>
public sealed class Star : IValueConverter
{
    public object Convert(object v, Type t, object p, CultureInfo c) => new GridLength(System.Convert.ToDouble(v, c), GridUnitType.Star);
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>곡이나 앨범과 즐겨찾기 전체를 받아 채운 하트나 빈 하트를 준다.</summary>
public sealed class Heart : IMultiValueConverter
{
    public object Convert(object[] v, Type t, object p, CultureInfo c) => v[1] is Favorites f && f.Has(v[0]) ? "\uEB52" : "\uEB51";
    public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>앨범과 담아 둔 앨범 전체를 받아 담았으면 "on" 을 준다.</summary>
public sealed class Kept : IMultiValueConverter
{
    public object Convert(object[] v, Type t, object p, CultureInfo c) => v[1] is Favorites f && f.Has(v[0]) ? "on" : "";
    public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>곡 줄(또는 방송), 지금 곡의 경로, 지금 자리의 번호를 받아 재생 중인 줄인지 정한다.</summary>
public sealed class IsCurrent : IMultiValueConverter
{
    public object Convert(object[] v, Type t, object p, CultureInfo c) =>
        v[0] is Music.Core.Radio.Station s ? v[1] is string at && at == s.Url : v[0] is TrackRow r && (r.QueueId is { } id ? v[2] is long now && now == id : v[1] is string path && path == r.Path);
    public object[] ConvertBack(object v, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}
