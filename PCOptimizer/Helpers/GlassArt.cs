using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PCOptimizer.Services;

namespace PCOptimizer.Helpers;

/// <summary>
/// "Glass" icons: a filled two-tone picture (48×48 design grid) on a frosted tile with a soft coloured glow.
/// Every part is drawn with plain vector shapes, so the icons stay sharp at any size and need no image files.
/// A part that cannot be drawn is skipped, so a mistake in one shape never breaks the menu.
/// </summary>
internal static class GlassArt
{
    // light and dark colour of each picture
    static readonly Dictionary<string,(string A,string B)> Colors=new()
    {
        ["trash"]=("#E4F77A","#7FB800"),["rocket"]=("#FFD27A","#F26B0F"),["eye"]=("#FFB0C0","#E0314B"),["fan"]=("#8BF0FF","#1C8ED6"),
        ["battery"]=("#9CF5B4","#1F9D55"),["game"]=("#FFA6D2","#C2255C"),["monitor"]=("#A9C8FF","#3D63F5"),["keyboard"]=("#FFD9A0","#D9822B"),
        ["gauge"]=("#D3C2FF","#7048E8"),["therm"]=("#FFB2A0","#E03131"),["wifi"]=("#9EEBFF","#1971C2"),["shield"]=("#A8F0C6","#12A150"),
        ["bulb"]=("#FFE58A","#F59F00"),["more"]=("#D6D8EE","#7A7DA6"),["pulse"]=("#8BF0FF","#1C8ED6"),["sliders"]=("#A9C8FF","#3D63F5"),
        ["curve"]=("#D6D8EE","#6B6E99"),["flame"]=("#FFD27A","#F2620F"),["plug"]=("#9CF5B4","#1F9D55"),["moon"]=("#D3C2FF","#7048E8"),
        ["bolt"]=("#FFE58A","#F08C00"),["home"]=("#D3C2FF","#7048E8"),["chip"]=("#D3C2FF","#7048E8"),["spark"]=("#E4F77A","#7FB800"),
        ["chart"]=("#F5B8FF","#B42FD1"),["globe"]=("#A9C8FF","#3D63F5"),["glyph"]=("#D6D8EE","#6B6E99"),
        // added in 1.4.48: one picture per tool, so sibling cards on a section page never share a picture
        ["clock"]=("#9EEBFF","#1971C2"),["list"]=("#C5D3FF","#4C6EF5"),["check"]=("#A8F0C6","#12A150"),["compare"]=("#F5B8FF","#B42FD1"),
        ["power"]=("#FFC9A0","#E8590C"),["bug"]=("#FFB2A0","#E03131"),["restore"]=("#B8F2E6","#0CA678"),["download"]=("#A9C8FF","#3D63F5"),
        ["camera"]=("#FFB0C0","#D6336C"),["mic"]=("#FFD0A6","#E8590C"),["folder"]=("#FFE08A","#F08C00"),["file"]=("#C5D3FF","#5C7CFA"),
        ["copy"]=("#D3C2FF","#7048E8"),["lock"]=("#A8F0C6","#2B8A3E"),["key"]=("#FFE08A","#E67700"),["gear"]=("#D6D8EE","#5C5F8A"),
        ["memory"]=("#9CF5B4","#2F9E44"),["watt"]=("#FFE58A","#E8590C"),["health"]=("#FFB0C0","#E0314B"),["report"]=("#B9E3FF","#1C7ED6"),
        ["sun"]=("#FFE58A","#F59F00"),["gpu"]=("#B8F5A0","#5C940D"),["rgb"]=("#FFFFFF","#868E96"),["drive"]=("#C5D3FF","#4263EB"),
        ["usb"]=("#B8F2E6","#0B7285"),["wrench"]=("#FFD9A0","#D9822B"),["signal"]=("#8BF0FF","#0C8599"),["server"]=("#C5D3FF","#3B5BDB"),
        ["onion"]=("#E5C2FF","#7E3BC5"),["bluetooth"]=("#9EC5FF","#1864AB"),["package"]=("#FFD9A0","#C26A1A"),["apps"]=("#A9C8FF","#5F3DC4"),
        ["wall"]=("#FFB2A0","#C92A2A"),["dice"]=("#D3C2FF","#6741D9"),
    };

    // Each part: kind (R rect, C circle, P filled path, S stroked path), numbers or path data, and the paint:
    // M = main gradient, H = highlight, D = dark tone, W = white; "o" opacity; "w" stroke width.
    static readonly Dictionary<string,string[]> Parts=new()
    {
        ["trash"]=["R 9 10 30 5 2.5 M","R 19 6 10 5 2 D","P M12 17h24l-2.2 22.5a4 4 0 0 1-4 3.5H18.2a4 4 0 0 1-4-3.5z M","R 18.5 21 3 16 1.5 H","R 26.5 21 3 16 1.5 H"],
        ["rocket"]=["P M24 4c7 5 10 13 9 22l-4 7H19l-4-7c-1-9 2-17 9-22z M","C 24 19 4.5 H","P M15 26l-6 6 1 6 8-5zM33 26l6 6-1 6-8-5z D","P M20 35h8l-1.5 7c-1 2-4 2-5 0z #FFB547"],
        ["eye"]=["P M24 11C13 11 6 20 4 24c2 4 9 13 20 13s18-9 20-13c-2-4-9-13-20-13z M","C 24 24 8.5 H","C 24 24 4 D","C 26.5 21.5 1.6 W"],
        ["fan"]=["F0 P M0-3C-2-10 0-19 6-19s6 9-6 16z M","F90 P M0-3C-2-10 0-19 6-19s6 9-6 16z M","F180 P M0-3C-2-10 0-19 6-19s6 9-6 16z M","F270 P M0-3C-2-10 0-19 6-19s6 9-6 16z M","C 24 24 5.5 D","C 24 24 2.5 H"],
        ["battery"]=["R 5 13 34 22 6 D","R 40 19.5 4 9 2 D","R 8.5 16.5 23 15 3.5 M","P M22 18l-6 7h5l-2 6 7-8h-5z W"],
        ["game"]=["P M14 13h20c6 0 9 5 10 12l1 6c.5 5-4 8-8 5l-5-4H16l-5 4c-4 3-8.5 0-8-5l1-6c1-7 4-12 10-12z M","R 11 21 9 3 1.5 H","R 14 18 3 9 1.5 H","C 32 20 2.3 H","C 36 25 2.3 H"],
        ["monitor"]=["R 4 7 40 27 5 D","R 7 10 34 21 3 M","P M7 26l10-8 7 5 9-9 8 7v7a3 3 0 0 1-3 3H10a3 3 0 0 1-3-3z H o.55","R 21 34 6 5 0 D","R 14 39 20 3.5 1.75 M"],
        ["keyboard"]=["R 3 12 42 25 6 M","R 8 17 3.6 3.6 1 H","R 13.6 17 3.6 3.6 1 H","R 19.2 17 3.6 3.6 1 H","R 24.8 17 3.6 3.6 1 H","R 30.4 17 3.6 3.6 1 H","R 36 17 3.6 3.6 1 H",
            "R 8 23 3.6 3.6 1 H","R 13.6 23 3.6 3.6 1 H","R 19.2 23 3.6 3.6 1 H","R 24.8 23 3.6 3.6 1 H","R 30.4 23 3.6 3.6 1 H","R 36 23 3.6 3.6 1 H","R 13 29.5 22 3.5 1.75 H"],
        ["gauge"]=["P M5 34a19 19 0 0 1 38 0z M","P M10 34a14 14 0 0 1 28 0z D","S M24 34l9-12 W w3.5","C 24 34 4 W","C 12 27 1.6 H","C 16 20 1.6 H","C 24 17 1.6 H"],
        ["therm"]=["R 19 4 10 28 5 D","C 24 35 9 M","R 21.5 14 5 18 2.5 M","C 21 32 2.5 H"],
        ["wifi"]=["P M4 18a29 29 0 0 1 40 0l-4.5 4.5a22.5 22.5 0 0 0-31 0z D","P M11.5 25.5a18.5 18.5 0 0 1 25 0L32 30a12 12 0 0 0-16 0z M","C 24 37 5 M"],
        ["shield"]=["P M24 4l17 6v12c0 11-7 19-17 22C14 41 7 33 7 22V10z M","P M24 4l17 6v12c0 11-7 19-17 22z D o.45","S M16 24l6 6 11-12 W w4"],
        ["bulb"]=["P M24 4a14 14 0 0 0-8 25.5c1.3 1 2 2.4 2 4V35h12v-1.5c0-1.6.7-3 2-4A14 14 0 0 0 24 4z M","R 18 37 12 3.5 1.75 D","R 20 42 8 3 1.5 D","S M17 15a8 8 0 0 1 6-5 W w3 o.8"],
        ["globe"]=["C 24 24 19 M","P M12 14c4 1 6 4 5 7s-5 3-5 7 4 4 4 9c-5-3-9-8-9-14 0-3 2-6 5-9zM30 7c2 3 0 6 3 8s6 0 8 3c2 5 0 11-4 15-1-4-5-4-6-8s3-5 1-8-5-2-6-5 2-5 4-5z H o.7"],
        ["pulse"]=["R 4 8 40 32 8 D","S M8 25h8l4-9 6 17 5-11 2 3h7 M w4"],
        ["sliders"]=["R 5 9.5 38 5 2.5 D","C 30 12 6 M","C 30 12 2.4 H","R 5 21.5 38 5 2.5 D","C 16 24 6 M","C 16 24 2.4 H","R 5 33.5 38 5 2.5 D","C 34 36 6 M","C 34 36 2.4 H"],
        ["curve"]=["R 4 6 40 36 7 D","P M9 36c8 0 9-4 13-10s7-14 17-15v25H9z M","C 22 26 3 W","C 33 13 3 W"],
        ["flame"]=["P M24 3c2 8 13 12 13 25a13 13 0 0 1-26 0c0-7 4-10 6-15 1 4 3 6 5 6 1-6 0-11 2-16z M","P M24 26c3 4 6 6 6 10a6 6 0 0 1-12 0c0-4 4-6 6-10z H"],
        ["plug"]=["R 16 4 4 10 2 D","R 28 4 4 10 2 D","P M11 13h26v7a13 13 0 0 1-26 0z M","R 21 32 6 12 3 D","P M25 16l-5 7h4l-2 6 6-8h-4z W"],
        ["moon"]=["P M30 5a19 19 0 1 0 13 27A15 15 0 0 1 30 5z M","C 17 20 2.5 H o.6","C 22 32 3.5 H o.5"],
        ["bolt"]=["P M28 3L9 27h12l-3 18 21-26H27z M","P M28 3L9 27h12z H o.35"],
        ["home"]=["P M24 5l19 15v20a4 4 0 0 1-4 4H9a4 4 0 0 1-4-4V20z M","R 19 28 10 16 2 H"],
        ["chip"]=["R 11 11 26 26 6 M","R 18 18 12 12 3 H","R 14.5 4 3 6 1.5 D","R 22.5 4 3 6 1.5 D","R 30.5 4 3 6 1.5 D","R 14.5 38 3 6 1.5 D","R 22.5 38 3 6 1.5 D","R 30.5 38 3 6 1.5 D",
            "R 4 14.5 6 3 1.5 D","R 4 22.5 6 3 1.5 D","R 4 30.5 6 3 1.5 D","R 38 14.5 6 3 1.5 D","R 38 22.5 6 3 1.5 D","R 38 30.5 6 3 1.5 D"],
        ["spark"]=["P M20 6l4 11 11 4-11 4-4 11-4-11-11-4 11-4z M","P M36 28l2 5 5 2-5 2-2 5-2-5-5-2 5-2z D"],
        ["chart"]=["R 6 24 9 18 3 D","R 19.5 10 9 32 3 M","R 33 18 9 24 3 D"],
        ["more"]=["C 12 24 5 M","C 24 24 5 M","C 36 24 5 M"],
        ["clock"]=["C 24 24 19 M","C 24 24 14 D o.3","S M24 13v11l7 5 W w3.5","C 24 24 2.6 W"],
        ["list"]=["R 7 6 34 36 6 M","C 15 15.5 2.3 W","R 20 14 15 3 1.5 H","C 15 24 2.3 W","R 20 22.5 15 3 1.5 H","C 15 32.5 2.3 W","R 20 31 11 3 1.5 H"],
        ["check"]=["C 24 24 19 M","C 24 24 14 D o.25","S M15 24.5l6 6 12-13 W w4.5"],
        ["compare"]=["R 5 20 15 22 3.5 D","R 28 8 15 34 3.5 M","S M15 11h9M21 7.5l3.5 3.5-3.5 3.5 D w2.8"],
        ["power"]=["S M15 13.5a14 14 0 1 0 18 0 M w5","S M24 6v16 D w5"],
        ["bug"]=["P M24 15c7 0 11 6 11 13s-4 14-11 14-11-7-11-14 4-13 11-13z M","C 24 13 6.5 D","S M13 23l-6-3M35 23l6-3M12 31H5M36 31h7M14 38l-5 4M34 38l5 4 D w2.8","R 22.8 20 2.4 20 1.2 H o.7"],
        ["restore"]=["S M10 24a14 14 0 1 0 4.5-10.3 M w4.5","P M5 8.5l1.5 12.5 11.5-4z M","S M24 16v8.5l5.5 4 D w3.5"],
        ["download"]=["R 6 35 36 8 4 D","P M20 5h8v15h7.5L24 32.5 12.5 20H20z M"],
        ["camera"]=["P M16 14l3-5h10l3 5z D","R 4 13 40 28 7 M","C 24 27 9.5 D","C 24 27 5.5 H","C 37 19 2 W"],
        ["mic"]=["R 17 4 14 25 7 M","S M11 22a13 13 0 0 0 26 0M24 35v7M17 43h14 D w3.2","R 21 9 2.6 12 1.3 H o.8"],
        ["folder"]=["P M4 12a4 4 0 0 1 4-4h11l4 5h17a4 4 0 0 1 4 4v3H4z D","R 4 17 40 24 4 M","R 9 22 16 3 1.5 H o.7"],
        ["file"]=["P M12 4h17l11 11v25a4 4 0 0 1-4 4H12a4 4 0 0 1-4-4V8a4 4 0 0 1 4-4z M","P M29 4v11h11z D","R 14 23 20 3 1.5 H","R 14 30 14 3 1.5 H"],
        ["copy"]=["R 5 12 25 31 5 D","R 17 5 26 31 5 M","R 22 13 16 3 1.5 H","R 22 20 12 3 1.5 H","R 22 27 14 3 1.5 H"],
        ["lock"]=["S M15 21v-5a9 9 0 0 1 18 0v5 D w4.5","R 9 20 30 23 6 M","C 24 30 3.2 D","R 22.5 31 3 6 1.5 D"],
        ["key"]=["C 15 24 11 M","C 15 24 4.2 D","R 23 21.5 21 5 2 M","R 33 25 4.5 8 1.5 M","R 39.5 25 4.5 6 1.5 M"],
        ["gear"]=["F0 R -3.5 -21 7 9 2.5 M","F45 R -3.5 -21 7 9 2.5 M","F90 R -3.5 -21 7 9 2.5 M","F135 R -3.5 -21 7 9 2.5 M","F180 R -3.5 -21 7 9 2.5 M","F225 R -3.5 -21 7 9 2.5 M","F270 R -3.5 -21 7 9 2.5 M","F315 R -3.5 -21 7 9 2.5 M","C 24 24 15 M","C 24 24 6.5 D"],
        ["memory"]=["R 4 13 40 19 3 M","R 8 17 7 11 1.5 D","R 17 17 7 11 1.5 D","R 26 17 7 11 1.5 D","R 35 17 5 11 1.5 D","R 7 33 2.4 5 .8 D","R 11 33 2.4 5 .8 D","R 15 33 2.4 5 .8 D","R 19 33 2.4 5 .8 D","R 27 33 2.4 5 .8 D","R 31 33 2.4 5 .8 D","R 35 33 2.4 5 .8 D","R 39 33 2.4 5 .8 D"],
        ["watt"]=["R 15 4 3 6 1.5 D","R 22.5 4 3 6 1.5 D","R 30 4 3 6 1.5 D","R 15 38 3 6 1.5 D","R 22.5 38 3 6 1.5 D","R 30 38 3 6 1.5 D","R 9 9 30 30 7 M","P M27 13l-9 12.5h6.5l-2.5 10 9-12.5h-6.5z W"],
        ["health"]=["P M24 42L9 28C2 21 4 8 15 8c4 0 7 2 9 5 2-3 5-5 9-5 11 0 13 13 6 20z M","S M9 25h8l3.5-6 5 11 3-5h10 W w3"],
        ["report"]=["P M12 4h17l11 11v25a4 4 0 0 1-4 4H12a4 4 0 0 1-4-4V8a4 4 0 0 1 4-4z M","P M29 4v11h11z D","R 14 28 4.5 10 1.5 D","R 21.5 21 4.5 17 1.5 D","R 29 25 4.5 13 1.5 D"],
        ["sun"]=["F0 R -2 -21 4 7 2 D","F45 R -2 -21 4 7 2 D","F90 R -2 -21 4 7 2 D","F135 R -2 -21 4 7 2 D","F180 R -2 -21 4 7 2 D","F225 R -2 -21 4 7 2 D","F270 R -2 -21 4 7 2 D","F315 R -2 -21 4 7 2 D","C 24 24 10.5 M","C 21 21 3 H o.6"],
        ["gpu"]=["R 3 11 38 24 4 M","C 15 23 7.5 D","C 15 23 3 H","C 30.5 23 5.5 D","C 30.5 23 2.2 H","R 41 13 4 20 2 D","R 8 35 22 5 1.5 D"],
        ["rgb"]=["C 18 18 11 #FF5A6E o.85","C 30 18 11 #3DDC84 o.85","C 24 29 11 #4C8DFF o.85"],
        ["drive"]=["R 5 10 38 28 6 M","R 10 15 20 3 1.5 H","R 10 30 14 3 1.5 D","C 36 31 2.6 W"],
        ["usb"]=["R 16 4 16 12 2 D","R 19 7.5 3 3 .5 H","R 26 7.5 3 3 .5 H","P M13 16h22v12a11 11 0 0 1-22 0z M","R 21 38 6 7 2 D"],
        ["wrench"]=["P M33 5a10 10 0 0 0-9.5 13L6 35.5a4.2 4.2 0 0 0 6 6L29.5 24A10 10 0 0 0 43 14.5l-6 6-6-1-1-6 6-6A10 10 0 0 0 33 5z M","C 9.5 38.5 1.8 H"],
        ["signal"]=["R 5 32 7 10 2 D","R 15 25 7 17 2 M","R 25 17 7 25 2 M","R 35 8 7 34 2 D"],
        ["server"]=["R 6 5 36 11 3 M","R 6 18.5 36 11 3 M","R 6 32 36 11 3 D","C 12 10.5 1.9 W","C 12 24 1.9 W","C 12 37.5 1.9 W","R 28 9.5 10 2.2 1.1 H","R 28 23 10 2.2 1.1 H"],
        ["onion"]=["P M24 8c6 6 15 12 15 21a15 15 0 0 1-30 0c0-9 9-15 15-21z M","S M24 14c-5 6-8 10-8 15a8 8 0 0 0 16 0c0-5-3-9-8-15z H w2","S M24 19v21 H w1.8","P M24 8c1-2 3.5-4 7-4-1 2.5-3.5 3.5-7 4z D"],
        ["bluetooth"]=["R 10 4 28 40 14 M","S M17 17l14 13-7 6V12l7 6-14 13 W w3"],
        ["package"]=["P M24 4l18 9v22L24 44 6 35V13z M","P M24 22l18-9v22L24 44z D o.55","S M6 13l18 9 18-9M24 22v22 H w1.6","P M15 8.5l18 9v6l-4-2v-6l-18-9z H o.7"],
        ["apps"]=["R 6 6 16 16 4.5 M","R 26 6 16 16 4.5 D","R 6 26 16 16 4.5 D","R 26 26 16 16 4.5 M"],
        ["wall"]=["R 4 8 19 9 2 M","R 25 8 19 9 2 M","R 4 20 9 9 2 D","R 15 20 18 9 2 D","R 35 20 9 9 2 D","R 4 32 19 9 2 M","R 25 32 19 9 2 M"],
        ["dice"]=["R 7 7 34 34 8 M","C 16 16 3 W","C 32 16 3 W","C 24 24 3 W","C 16 32 3 W","C 32 32 3 W"],
    };

    /// <summary>Which picture a menu entry or tool uses (null = draw its symbol-font glyph on the glass tile).</summary>
    internal static string? NameFor(string label,string page)=>label switch
    {
        // ── Performance
        "Power plan"=>"bolt",
        "CPU power limits"=>"watt",
        "Speed limits" or "CPU & GPU speed limits"=>"gauge",
        "CPU undervolt" or "CPU efficiency tuning" or "CPU Monitor"=>"chip",
        "Memory usage" or "Top memory users"=>"memory",
        "Windows tweaks"=>"sliders",
        "Startup apps"=>"rocket",
        "Startup services" or "Services that start automatically"=>"gear",
        // ── Cooling
        "Live sensors" or "Hardware overview"=>"pulse",
        "Fan mode" or "Fan Control"=>"fan",
        "Fan control" or "Fan control method"=>"sliders",
        "Fan curve"=>"curve",
        "Temperature limit" or "Temperature threshold"=>"therm",
        "Stress test" or "CPU Stress Test" or "CPU stress test"=>"flame",
        "Cooling health"=>"health",
        // ── Gaming
        "Game profiles" or "Smart gaming mode"=>"game",
        "Game FPS"=>"pulse",
        "Game history"=>"clock",
        "Session reports"=>"report",
        "Shader caches"=>"trash",
        // ── Battery & Power
        "Battery controls"=>"battery",
        "Battery health"=>"health",
        "Battery history"=>"chart",
        "Shutdown timer"=>"clock",
        "What woke my PC?"=>"sun",
        "Sleep options"=>"moon",
        "Charger detective"=>"plug",
        // ── Hardware
        "System report" or "Full report"=>"report",
        "GPU mode"=>"gpu",
        "Display" or "Screen"=>"monitor",
        "Keyboard light" or "Keyboard backlight"=>"keyboard",
        "RGB effects" or "Keyboard effects"=>"rgb",
        "Firmware" or "Manufacturer controls"=>"chip",
        "Driver updates"=>"download",
        "Compatibility"=>"check",
        "SSD health"=>"drive",
        "USB monitor"=>"usb",
        // ── Network
        "Live traffic" or "Live app traffic"=>"pulse",
        "Live connections"=>"globe",
        "Connection log"=>"list",
        "App bandwidth"=>"gauge",
        "Downloads" or "Download with a speed limit"=>"download",
        "App focus"=>"rocket",
        "Network repair" or "Quick fixes"=>"wrench",
        "Ping & jitter" or "Connection quality"=>"signal",
        "DNS switcher" or "DNS benchmark & switcher"=>"server",
        "Tor" or "Tor network"=>"onion",
        "WireGuard" or "WireGuard VPN"=>"lock",
        "Psiphon"=>"key",
        "Windows VPN" or "Windows VPNs"=>"shield",
        "Wi-Fi doctor"=>"wifi",
        "Bluetooth diagnostics"=>"bluetooth",
        // ── Maintenance
        "Junk cleaner"=>"trash",
        "Uninstaller"=>"package",
        "Large files"=>"file",
        "Duplicate files"=>"copy",
        "Optimize drives"=>"drive",
        "Right-click menu"=>"more",
        "System Restore"=>"restore",
        "App updates"=>"download",
        "Built-in apps"=>"apps",
        // ── Security & Privacy
        "Privacy eraser"=>"eye",
        "Privacy switches"=>"sliders",
        "File shredder"=>"trash",
        "Password generator"=>"dice",
        "App firewall" or "Other apps"=>"wall",
        "Windows apps"=>"apps",
        "Vault"=>"lock",
        "Passwords"=>"key",
        "Camera & microphone"=>"camera",
        // ── Reports
        "Performance comparison" or "CPU and RAM before and after"=>"compare",
        "Activity log"=>"list",
        "Self-test"=>"check",
        "Performance timeline"=>"clock",
        "Boot tracker"=>"power",
        "Crash analysis" or "Crash detective"=>"bug",
        "Change history"=>"restore",
        // ── menu entries and section titles
        "Insights"=>"bulb",
        "Fans & Thermals" or "Thermals"=>"fan",
        "Privacy"=>"eye",
        "Disk & Tools" or "Reports" or "PC history"=>"chart",
        "System info" or "Hardware"=>"chip",
        "ASUS" or "Device Control"=>"keyboard",
        "Network" or "Connections"=>"wifi",
        "Tor & VPN"=>"globe",
        "Settings" or "Appearance"=>"sliders",
        "Gaming"=>"game",
        "Performance" or "Speed"=>"bolt",
        "Cooling"=>"fan",
        "Battery" or "Battery & Power" or "Sleep & power"=>"battery",
        "Care" or "PC care" or "Maintenance"=>"spark",
        "Protect" or "Protection" or "Security & Privacy"=>"shield",
        "Dashboard" or "Home"=>"home",
        "Apps & cleanup"=>"apps",
        "Device health"=>"health",
        "Access watch"=>"camera",
        _=>page switch
        {
            "speed"=>"bolt","cooling"=>"fan","gaming"=>"game","battery"=>"battery","hardware"=>"chip","connections"=>"wifi",
            "care"=>"spark","protect"=>"shield","insight"=>"chart","dashboard"=>"home","insights"=>"bulb","settings"=>"sliders",
            "cleaner"=>"trash","startup"=>"rocket","privacy"=>"eye","tools"=>"chart","sysinfo"=>"chip","performance"=>"bolt","thermal"=>"fan",
            "asus"=>"keyboard","network"=>"wifi","torvpn"=>"globe","firewall"=>"wall","vault"=>"lock","passwords"=>"key","log"=>"list","selftest"=>"check",
            "kitgame"=>"game","kithealth"=>"health","kitpower"=>"battery","kitwifi"=>"wifi","kitapps"=>"apps","kitwatch"=>"camera","kitreports"=>"chart",
            _=>null
        }
    };

    /// <summary>Every picture name that has its own drawing (for checks and pickers).</summary>
    internal static IEnumerable<string> Names=>Parts.Keys;

    /// <summary>Light and dark colour of a picture (the neutral pair when there is none).</summary>
    internal static (Color A,Color B) ColorsOf(string? name)
    {
        var pair=name!=null&&Colors.TryGetValue(name,out var p)?p:Colors["glyph"];
        return (C(pair.A),C(pair.B));
    }

    static Color C(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
    static Color Alpha(Color c,byte a)=>Color.FromArgb(a,c.R,c.G,c.B);
    static Color Tint(Color c,double f)=>Color.FromRgb((byte)(c.R+(255-c.R)*f),(byte)(c.G+(255-c.G)*f),(byte)(c.B+(255-c.B)*f));
    static Color Shade(Color c,double k)=>Color.FromRgb((byte)(c.R*k),(byte)(c.G*k),(byte)(c.B*k));
    static double N(string s)=>double.Parse(s,CultureInfo.InvariantCulture);

    static bool LightBackground()
    {
        try{var c=ThemeService.GetColor("BgBrush");return (0.2126*c.R+0.7152*c.G+0.0722*c.B)/255>0.55;}catch{return false;}
    }

    /// <summary>
    /// A 112×112 glass tile. <paramref name="tint"/> replaces the picture's own colours when the user chose
    /// accent-coloured or plain menu icons in Appearance.
    /// </summary>
    internal static DrawingImage Tile(string? name,Color? tint,string glyph,FontFamily font)
    {
        name??="glyph";
        var pair=Colors.TryGetValue(name,out var p)?p:Colors["glyph"];
        Color a=C(pair.A),b=C(pair.B);
        if(tint is {} t){a=Tint(t,.45);b=Shade(t,.72);}
        bool light=LightBackground();
        var group=new DrawingGroup();
        using(var d=group.Open())
        {
            d.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,112,112));
            var box=new Rect(8,8,96,96);
            var shape=new RectangleGeometry(box,28,28);
            d.PushClip(shape);
            d.DrawRectangle(new SolidColorBrush(light?Color.FromArgb(150,255,255,255):Color.FromArgb(18,255,255,255)),null,box);
            var glow=new RadialGradientBrush(Alpha(b,light?(byte)120:(byte)176),Alpha(b,0))
                {Center=new Point(.5,1.25),GradientOrigin=new Point(.5,1.25),RadiusX=.85,RadiusY=.85};
            d.DrawRectangle(glow,null,box);
            // thin light line along the top edge, like the rim of a glass pane
            d.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(light?(byte)200:(byte)60,255,255,255)),1.4),new Point(30,9),new Point(82,9));
            d.Pop();
            d.DrawGeometry(null,new Pen(new SolidColorBrush(light?Color.FromArgb(34,0,0,0):Color.FromArgb(48,255,255,255)),1.2),shape);

            var main=new LinearGradientBrush(a,b,new Point(0,0),new Point(0,1));
            if(name=="glyph"||!Parts.TryGetValue(name,out var parts))
            {
                DrawGlyph(d,glyph,font,main);
            }
            else
            {
                const double size=56;
                d.PushTransform(new TranslateTransform((112-size)/2,(112-size)/2));
                d.PushTransform(new ScaleTransform(size/48,size/48));
                foreach(var part in parts)
                {
                    try{DrawPart(d,part,main,a,b,tint!=null);}catch{/* skip a part that cannot be drawn */}
                }
                d.Pop();d.Pop();
            }
        }
        var image=new DrawingImage(group);
        if(image.CanFreeze)image.Freeze();
        return image;
    }

    static void DrawGlyph(DrawingContext d,string glyph,FontFamily font,Brush brush)
    {
        if(string.IsNullOrEmpty(glyph))return;
        try
        {
            var ft=new FormattedText(glyph,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal),70,brush,1);
            var g=ft.BuildGeometry(new Point());var r=g.Bounds;
            if(r.IsEmpty||r.Width==0||r.Height==0)return;
            var scale=Math.Min(52/r.Width,52/r.Height);
            d.PushTransform(new MatrixTransform(scale,0,0,scale,56-(r.X+r.Width/2)*scale,56-(r.Y+r.Height/2)*scale));
            d.DrawGeometry(brush,new Pen(brush,1.2/scale){LineJoin=PenLineJoin.Round},g);
            d.Pop();
        }
        catch{}
    }

    static void DrawPart(DrawingContext d,string part,Brush main,Color a,Color b,bool mono)
    {
        double? rotate=null;
        if(part.StartsWith('F'))
        {   // one fan blade: rotated around the centre of the 48 grid
            int space=part.IndexOf(' ');
            rotate=N(part[1..space]);
            part=part[(space+1)..];
        }
        var words=part.Split(' ');
        string kind=words[0];
        double opacity=1,width=3;
        var rest=words.Skip(1).ToList();
        while(rest.Count>0&&(rest[^1].StartsWith('o')||rest[^1].StartsWith('w'))&&rest[^1].Length>1&&(char.IsDigit(rest[^1][1])||rest[^1][1]=='.'))
        {
            var last=rest[^1];rest.RemoveAt(rest.Count-1);
            if(last[0]=='o')opacity=N(last[1..]);else width=N(last[1..]);
        }
        string paint=rest[^1];rest.RemoveAt(rest.Count-1);
        Brush brush=paint switch
        {
            "M"=>mono?new SolidColorBrush(Colors255(255,255,255,255)):main,
            "H"=>mono?new SolidColorBrush(b):new SolidColorBrush(Color.FromArgb(204,255,255,255)),
            "D"=>mono?new SolidColorBrush(Color.FromArgb(176,255,255,255)):new SolidColorBrush(b),
            "W"=>mono?new SolidColorBrush(b):Brushes.White,
            _=>new SolidColorBrush(C(paint))
        };
        if(opacity<1)d.PushOpacity(opacity);
        if(rotate is double angle){d.PushTransform(new TranslateTransform(24,24));d.PushTransform(new RotateTransform(angle));}
        switch(kind)
        {
            case "R":
                var r=rest.Select(N).ToArray();
                d.DrawRoundedRectangle(brush,null,new Rect(r[0],r[1],r[2],r[3]),r[4],r[4]);
                break;
            case "C":
                var c=rest.Select(N).ToArray();
                d.DrawEllipse(brush,null,new Point(c[0],c[1]),c[2],c[2]);
                break;
            case "P":
                d.DrawGeometry(brush,null,Geometry.Parse("F1 "+string.Join(' ',rest)));
                break;
            case "S":
                d.DrawGeometry(null,new Pen(brush,width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round},Geometry.Parse(string.Join(' ',rest)));
                break;
        }
        if(rotate!=null){d.Pop();d.Pop();}
        if(opacity<1)d.Pop();
    }
    static Color Colors255(byte a,byte r,byte g,byte b)=>Color.FromArgb(a,r,g,b);
}
