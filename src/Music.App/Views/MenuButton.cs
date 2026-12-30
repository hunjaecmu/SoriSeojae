using System.Windows;
using System.Windows.Controls;
using Music.App.Models;

namespace Music.App.Views;

/// <summary>왼쪽 메뉴의 한 항목</summary>
public sealed class MenuButton : Button
{
    public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(nameof(Current), typeof(Section), typeof(MenuButton), new(Section.None, (o, _) => ((MenuButton)o).Update()));
    static readonly DependencyPropertyKey chosen = DependencyProperty.RegisterReadOnly(nameof(Chosen), typeof(bool), typeof(MenuButton), new(false));
    public static readonly DependencyProperty ChosenProperty = chosen.DependencyProperty;

    public string Glyph { get; set; } = "";
    public Section Section { get => field; set { field = value; CommandParameter = value; Update(); } }
    /// <summary>지금 열린 메뉴</summary>
    public Section Current { get => (Section)GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }
    public bool Chosen => (bool)GetValue(ChosenProperty);

    void Update()
    {
        SetValue(chosen, Current == Section);
        System.Windows.Automation.AutomationProperties.SetItemStatus(this, Chosen ? "선택됨" : "");
    }
}
