using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Helpers;
using PCOptimizer.Services;

namespace PCOptimizer.Views;

/// <summary>Page look: card titles with glass pictures, the summary pills and the password strength line.</summary>
public partial class PrivacyView
{
    private void BuildHeads()
    {
        EraserHead.Content = RowArt.CardTitle("eye", "Privacy eraser", 34);
        SwitchHead.Content = RowArt.CardTitle("eye", "Privacy switches", 34);
        ShredHead.Content = RowArt.CardTitle("trash", "File shredder", 34);
        PassHead.Content = RowArt.CardTitle("shield", "Password generator", 34);
    }

    private void Pills(params (string text, ListUi.Tone tone)[] pills)
    {
        PSummary.Children.Clear();
        foreach (var (text, tone) in pills)
        {
            var p = ListUi.Pill(text, tone); p.Margin = new Thickness(0, 0, 8, 6);
            PSummary.Children.Add(p);
        }
    }

    /// <summary>Real counts for the open tab, shown as coloured pills under the tab bar.</summary>
    private void ShowSummary()
    {
        if (PSummary == null || TEraser == null) return;
        if (ShredEmpty != null) ShredEmpty.Visibility = _shred.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TEraser.IsChecked == true)
        {
            bool scanned = _cats.Any(c => c.SizeText != "not scanned yet");
            int ticked = _cats.Count(c => c.IsSelected);
            Pills(($"{_cats.Count} places checked", ListUi.Tone.Accent),
                  (scanned ? $"{Format.Bytes(_cats.Sum(c => c.SizeBytes))} found" : "Not scanned yet", scanned ? ListUi.Tone.Warn : ListUi.Tone.Neutral),
                  ($"{ticked} ticked to erase", ticked > 0 ? ListUi.Tone.Bad : ListUi.Tone.Neutral));
        }
        else if (TSwitches.IsChecked == true)
        {
            int on = _tweaks.Count(t => t.IsOn);
            Pills(($"{on} of {_tweaks.Count} switched on", on == _tweaks.Count ? ListUi.Tone.Good : ListUi.Tone.Accent),
                  ($"{_tweaks.Count - on} off", ListUi.Tone.Neutral),
                  ("Your account only", ListUi.Tone.Neutral));
        }
        else if (TShred.IsChecked == true)
        {
            int failed = _shred.Count(f => f.StartsWith("⚠"));
            Pills(($"{_shred.Count - failed} file(s) ready to shred", _shred.Count - failed > 0 ? ListUi.Tone.Bad : ListUi.Tone.Neutral),
                  (failed > 0 ? $"{failed} not shredded" : "Can't be undone", ListUi.Tone.Warn));
        }
        else Pills(("Made on this PC", ListUi.Tone.Good), ("Never saved or sent", ListUi.Tone.Neutral));
    }

    /// <summary>Length, character kinds and the strength in bits of the password options as set (the real pool sizes of the generator).</summary>
    private void ShowPassFacts()
    {
        if (PassFacts == null) return;
        int pool = (PUp.IsChecked == true ? 24 : 0) + (PLow.IsChecked == true ? 25 : 0) + (PDig.IsChecked == true ? 8 : 0) + (PSym.IsChecked == true ? 13 : 0);
        if (pool == 0) pool = 25; // the generator falls back to small letters
        int len = PassBox.Text.Length;
        double bits = len * Math.Log2(pool);
        var (word, tone) = bits >= 100 ? ("Very strong", ListUi.Tone.Good) : bits >= 70 ? ("Strong", ListUi.Tone.Good) : bits >= 50 ? ("Fair", ListUi.Tone.Warn) : ("Weak", ListUi.Tone.Bad);
        PassFacts.Children.Clear();
        foreach (var (text, t) in new[] { (word, tone), ($"{len} characters", ListUi.Tone.Neutral), ($"about {bits:0} bits", ListUi.Tone.Accent) })
        {
            var p = ListUi.Pill(text, t); p.Margin = new Thickness(0, 0, 8, 0);
            PassFacts.Children.Add(p);
        }
    }
}
