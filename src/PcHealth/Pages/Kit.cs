using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcHealth.Controls;
using PcHealth.Core;

namespace PcHealth.Pages;

/// <summary>Builders shared by the added pages: cards with a title, buttons that wait for their work, rows, choices.</summary>
public static class Kit
{
    public static Border Section(string title, string? sub, params UIElement?[] body)
    {
        var v = B.V(B.T(title, "H2"));
        if (!string.IsNullOrEmpty(sub)) v.Children.Add(B.T(sub, "Label", 12, wrap: true).Margin(0, 2, 0, 6));
        foreach (var b in body) if (b != null) v.Children.Add(b);
        return B.Card(v).Margin(0, 0, 12, 12);
    }

    /// <summary>A button that is disabled and shows "…" while its work runs.</summary>
    public static Button Act(string text, Func<Task> run, string? glyph = null, string style = "Btn")
    {
        Button? b = null;
        b = B.Btn(text, async () =>
        {
            if (!b!.IsEnabled) return;
            b.IsEnabled = false;
            var old = b.Content;
            b.Content = Loc.T(text) + " …";
            try { await run(); }
            catch (Exception ex) { Ask.Info("うまくいきませんでした: " + ex.Message); }
            finally { b.Content = old; b.IsEnabled = true; }
        }, style, glyph);
        return b;
    }

    public static Button Small(string text, Action run, string style = "GhostBtn")
    {
        var b = B.Btn(text, run, style);
        b.Padding = new Thickness(10, 3, 10, 4);
        b.FontSize = 12;
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    public static StackPanel Buttons(params UIElement[] buttons)
    {
        var p = new WrapPanel();
        foreach (var b in buttons) { if (b is FrameworkElement f) f.Margin = new Thickness(0, 6, 8, 0); p.Children.Add(b); }
        return B.V(p);
    }

    public static TextBlock Note(string text, Brush? fg = null) => B.T(text, "Label", 12, fg, wrap: true).Margin(0, 4, 0, 4);

    public static UIElement Issue(Level level, string title, string detail = "") => B.IssueRow(level, title, detail);

    /// <summary>Text on the left, a value on the right.</summary>
    public static UIElement Line(string left, string right, Brush? fg = null, UIElement? extra = null)
    {
        var l = B.T(left, "Body", 12.5).With(t => { t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; });
        var r = B.T(right, "Body", 12.5, fg ?? B.Br("Dim")).With(t => { t.Margin = new Thickness(12, 0, 0, 0); t.HorizontalAlignment = HorizontalAlignment.Right; t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.MaxWidth = 340; });
        var g = B.Cols("*,Auto,Auto", l, r, extra);
        if (extra is FrameworkElement fe) fe.Margin = new Thickness(8, 0, 0, 0);
        g.Margin = new Thickness(0, 4, 0, 4);
        return g;
    }

    /// <summary>A row of chips; one is chosen.</summary>
    public static UIElement Choice<T>(string? text, (string Label, T Value)[] options, T current, Action<T> set)
    {
        var row = new WrapPanel();
        string group = Guid.NewGuid().ToString();
        foreach (var (label, value) in options)
        {
            var rb = new RadioButton { Style = B.S("Chip"), Content = Loc.T(label), GroupName = group, IsChecked = Equals(value, current), Margin = new Thickness(0, 4, 6, 0) };
            rb.Checked += (_, _) => set(value);
            row.Children.Add(rb);
        }
        return text == null ? row : B.V(B.T(text, "Body", 13), row.Margin(0, 4, 0, 0)).Margin(0, 6, 0, 6);
    }

    public static CheckBox Switch(string text, string? sub, bool value, Action<bool> set)
    {
        var content = B.V(B.T(text, "Body", 13.5));
        if (!string.IsNullOrEmpty(sub)) content.Children.Add(B.T(sub, "Label", 11.5, wrap: true));
        var cb = new CheckBox { Style = B.S("Switch"), IsChecked = value, Content = content, Margin = new Thickness(0, 6, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetName(cb, text);
        RoutedEventHandler changed = (_, _) => { set(cb.IsChecked == true); App.Settings.Save(); };
        cb.Checked += changed;
        cb.Unchecked += changed;
        return cb;
    }

    public static TextBox Field(string text, double width = 120, string? name = null)
    {
        var t = new TextBox { Style = B.S("Field"), Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center };
        if (name != null) System.Windows.Automation.AutomationProperties.SetName(t, name);
        return t;
    }

    public static UIElement Labeled(string label, UIElement field, string? after = null) =>
        B.H(B.T(label, "Body", 13).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 8, 0); }), field,
            after != null ? B.T(after, "Label", 12).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 0, 0); }) : null).Margin(0, 4, 0, 4);

    /// <summary>A list that is filled later; shows a quiet note until then.</summary>
    public static StackPanel Holder(string waiting = "まだ調べていません") => B.V(Note(waiting));

    public static void Fill(Panel p, IEnumerable<UIElement> items, string empty = "ありません")
    {
        p.Children.Clear();
        foreach (var i in items) p.Children.Add(i);
        if (p.Children.Count == 0) p.Children.Add(Note(empty));
    }

    public static void Fill(Panel p, params UIElement[] items) => Fill(p, (IEnumerable<UIElement>)items);

    /// <summary>A scroll page with two columns.</summary>
    public static UIElement TwoColumns(UIElement left, UIElement right) => B.Scroll(B.Cols("*,*", left, right));

    public static string Ago(DateTime t) => (DateTime.Now - t).TotalDays switch
    {
        < 1 => t.ToString("H:mm"),
        < 365 => t.ToString("M/d H:mm"),
        _ => t.ToString("yyyy/M/d"),
    };

    /// <summary>A tiny bar for a share of something (0–1).</summary>
    public static UIElement Bar(double frac, Color c, double width = 120) =>
        new BarMeter { Width = width, Height = 6, Value = Math.Clamp(frac, 0, 1), StartColor = c, EndColor = c, VerticalAlignment = VerticalAlignment.Center };

    public static string? PickFolder(string description)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = Loc.T(description), UseDescriptionForTitle = true };
        return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
    }

    public static string? SaveFile(string name, string filter)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public static string? OpenFile(string filter)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }
}
