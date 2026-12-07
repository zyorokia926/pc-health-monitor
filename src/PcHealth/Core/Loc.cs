using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PcHealth.Core;

/// <summary>
/// English display. The screens are written in Japanese; when English is chosen, fixed texts are
/// swapped through a table (Assets/en.json) as they are created, and the open window is swept
/// once a second for texts set later. Texts built from numbers at run time stay Japanese.
/// </summary>
public static class Loc
{
    private static Dictionary<string, string>? _en;
    public static bool English => _en != null;

    public static void Init(string language)
    {
        if (language != "en") return;
        try
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream("en.json");
            if (s != null) _en = JsonSerializer.Deserialize<Dictionary<string, string>>(s);
        }
        catch (Exception) { _en = null; }
    }

    public static string T(string text) => _en != null && text != null && _en.TryGetValue(text, out var e) ? e : text!;

    /// <summary>Translates every fixed text under <paramref name="root"/> (visual and logical children).</summary>
    public static void Apply(DependencyObject root)
    {
        if (_en == null) return;
        var seen = new HashSet<DependencyObject>();
        Walk(root, seen);
    }

    private static void Walk(DependencyObject d, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(d)) return;
        switch (d)
        {
            case Window w: w.Title = T(w.Title); break;
            case TextBlock tb:
                if (tb.Inlines.Count <= 1) { var t = T(tb.Text); if (!ReferenceEquals(t, tb.Text) && t != tb.Text) tb.Text = t; }
                else foreach (var r in tb.Inlines.OfType<Run>()) r.Text = T(r.Text);
                break;
            case HeaderedItemsControl h when h.Header is string hs: h.Header = T(hs); break;
            case HeaderedContentControl hc when hc.Header is string hcs: hc.Header = T(hcs); break;
            case ContentControl cc when cc.Content is string cs: cc.Content = T(cs); break;
            case DataGrid g: foreach (var c in g.Columns) if (c.Header is string gs) c.Header = T(gs); break;
        }
        if (d is FrameworkElement fe && fe.ToolTip is string tip) fe.ToolTip = T(tip);
        if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
        {
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i), seen);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(child, seen);
    }
}
