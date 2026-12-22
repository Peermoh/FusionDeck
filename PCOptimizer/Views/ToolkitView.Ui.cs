using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCOptimizer.Helpers;
using Tone=PCOptimizer.Helpers.ListUi.Tone;

namespace PCOptimizer.Views;

/// <summary>
/// Small building blocks shared by the report pages: a clear type scale (section 16 semibold, column titles
/// small caps 11.5, values 13.5 semibold, secondary 12.5), coloured state pills with an icon, flagged rows with a
/// warn-coloured bar so unusual readings stand out, and summary tiles.
/// </summary>
internal sealed partial class ToolkitView
{
    static Color ToneColour(Tone tone)
    {
        string key=tone switch{Tone.Good=>"GoodBrush",Tone.Warn=>"WarnBrush",Tone.Bad=>"BadBrush",Tone.Accent=>"AccentLightBrush",_=>"SubTextBrush"};
        return Application.Current?.TryFindResource(key) is SolidColorBrush b?b.Color:tone switch{
            Tone.Good=>Color.FromRgb(0x4A,0xDE,0x80),Tone.Warn=>Color.FromRgb(0xF5,0xB0,0x4A),Tone.Bad=>Color.FromRgb(0xF8,0x71,0x71),
            Tone.Accent=>Color.FromRgb(0x9D,0xA9,0xFF),_=>Color.FromRgb(0x9A,0x9E,0xB0)};
    }
    /// <summary>Value text: 13.5 semibold in the main text colour.</summary>
    static TextBlock Value(string text,string brush="TextBrush")
    {
        var t=Label(text,brush);t.FontSize=13.5;t.FontWeight=FontWeights.SemiBold;t.Margin=new Thickness(0,1,0,1);
        System.Windows.Documents.Typography.SetNumeralAlignment(t,FontNumeralAlignment.Tabular);
        return t;
    }
    /// <summary>Secondary text: 12.5 in the muted colour.</summary>
    static TextBlock Secondary(string text)
    {
        var t=Label(text,"SubTextBrush");t.FontSize=12.5;t.Margin=new Thickness(0,1,0,1);
        return t;
    }
    /// <summary>A rounded pill with an icon: green "On ✓", grey "Off", red "Blocked 🔒" and so on.</summary>
    internal static Border StatePill(string glyph,string text,Tone tone,double size=12.5)
    {
        var c=ToneColour(tone);
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        if(glyph.Length>0){
            var icon=new TextBlock{Text=glyph,FontSize=size,Margin=new Thickness(0,1,6,0),VerticalAlignment=VerticalAlignment.Center,Foreground=new SolidColorBrush(c)};
            icon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
            row.Children.Add(icon);
        }
        row.Children.Add(new TextBlock{Text=text,FontSize=size,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(c),VerticalAlignment=VerticalAlignment.Center});
        return new Border{
            Background=new SolidColorBrush(Color.FromArgb(0x2E,c.R,c.G,c.B)),
            BorderBrush=new SolidColorBrush(Color.FromArgb(0x55,c.R,c.G,c.B)),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),
            Padding=new Thickness(9,3,11,4),Margin=new Thickness(0,0,8,0),
            HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,Child=row};
    }
    internal const string GlyphCheck="\uE73E",GlyphOff="\uE711",GlyphLock="\uE72E",GlyphWarn="\uE7BA",GlyphClock="\uE823",GlyphInfo="\uE946";
    static Border OnOff(bool on,string onText="On",string offText="Off")=>on?StatePill(GlyphCheck,onText,Tone.Good):StatePill(GlyphOff,offText,Tone.Neutral);

    /// <summary>A row of summary tiles: small caps title over a large value; a toned value draws the eye.</summary>
    static WrapPanel Tiles(params (string Title,string Value,Tone Tone,string Tip)[] tiles)
    {
        var wrap=new WrapPanel{Margin=new Thickness(0,8,0,2)};
        foreach(var (title,value,tone,tip) in tiles)
        {
            var stack=new StackPanel();
            stack.Children.Add(ListUi.ColumnTitle(title));
            var v=new TextBlock{Text=value,FontSize=20,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,4,0,0)};
            if(tone==Tone.Neutral)v.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");else v.Foreground=new SolidColorBrush(ToneColour(tone));
            System.Windows.Documents.Typography.SetNumeralAlignment(v,FontNumeralAlignment.Tabular);
            stack.Children.Add(v);
            var tile=new Border{Child=stack,Padding=new Thickness(14,10,18,10),Margin=new Thickness(0,0,10,10),MinWidth=140,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10)};
            tile.SetResourceReference(Border.BackgroundProperty,"CardBrush");
            if(tone is Tone.Warn or Tone.Bad){var c=ToneColour(tone);tile.BorderBrush=new SolidColorBrush(Color.FromArgb(0x90,c.R,c.G,c.B));tile.BorderThickness=new Thickness(1,1,1,3);}
            else tile.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            if(tip.Length>0)tile.ToolTip=tip;
            wrap.Children.Add(tile);
        }
        return wrap;
    }

    /// <summary>
    /// A table whose rows can be flagged: a flagged row gets a coloured bar on the left and a faint wash so it
    /// stands out ("worth a look"). Cells are strings (shown as values / secondary text) or ready elements.
    /// </summary>
    static Grid FlagTable(string[] headers,double[] widths,IEnumerable<(object[] Cells,Tone? Flag,string Tip)> rows)
    {
        var grid=new Grid{Margin=new Thickness(0,8,0,0),UseLayoutRounding=true,Tag="ReportTable"};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(4)});
        foreach(var w in widths)grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(w,GridUnitType.Star)});
        void Put(UIElement e,int r,int c,int span=1){Grid.SetRow(e,r);Grid.SetColumn(e,c);if(span>1)Grid.SetColumnSpan(e,span);grid.Children.Add(e);}
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        for(int c=0;c<headers.Length;c++){var h=ListUi.ColumnTitle(headers[c]);h.Margin=new Thickness(10,4,8,8);Put(h,0,c+1);}
        int r=1;
        foreach(var (cells,flag,tip) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var line=new Border{BorderThickness=new Thickness(0,1,0,0),CornerRadius=new CornerRadius(0)};
            line.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
            if(flag is {} f){var c=ToneColour(f);line.Background=new SolidColorBrush(Color.FromArgb(0x1C,c.R,c.G,c.B));}
            if(tip.Length>0)line.ToolTip=tip;
            Put(line,r,0,headers.Length+1);
            if(flag is {} t){
                var bar=new Border{Width=4,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,4,0,4),Background=new SolidColorBrush(ToneColour(t))};
                Put(bar,r,0);
            }
            for(int c=0;c<headers.Length&&c<cells.Length;c++)
            {
                UIElement cell=cells[c] switch{
                    UIElement e=>e,
                    string s=>Value(s),
                    var o=>Value(o?.ToString()??"—")};
                if(cell is FrameworkElement fe){fe.Margin=new Thickness(10,9,8,9);fe.VerticalAlignment=VerticalAlignment.Center;if(tip.Length>0&&fe.ToolTip==null)fe.ToolTip=tip;}
                Put(cell,r,c+1);
            }
            r++;
        }
        return grid;
    }
    /// <summary>Two-line cell: a value with secondary text beneath.</summary>
    static StackPanel Stacked(string value,string detail,string brush="TextBrush")
    {
        var s=new StackPanel();
        s.Children.Add(Value(value,brush));
        if(detail.Length>0)s.Children.Add(Secondary(detail));
        return s;
    }
    /// <summary>A small round (?) that shows the longer explanation on hover or keyboard focus, so pages keep one short line visible.</summary>
    internal static Border HelpIcon(string text)
    {
        var q=new TextBlock{Text="?",FontSize=11.5,FontWeight=FontWeights.Bold,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        q.SetResourceReference(TextBlock.ForegroundProperty,"AccentLightBrush");
        var b=new Border{Width=18,Height=18,CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1.2),Child=q,Focusable=true,
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,Cursor=System.Windows.Input.Cursors.Help,
            ToolTip=new ToolTip{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxWidth=420}}};
        b.SetResourceReference(Border.BorderBrushProperty,"AccentLightBrush");
        ToolTipService.SetInitialShowDelay(b,150);ToolTipService.SetShowDuration(b,60000);
        System.Windows.Automation.AutomationProperties.SetHelpText(b,text);
        System.Windows.Automation.AutomationProperties.SetName(b,"Help");
        return b;
    }
}
