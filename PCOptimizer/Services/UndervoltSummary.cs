using System.Globalization;
using System.Text.RegularExpressions;

namespace PCOptimizer.Services;

/// <summary>
/// The numbers behind the "Stock vs your undervolt" comparison, read back from the newest automatic finder
/// report in the history. Reading the saved report (instead of a second file) means runs made with older
/// versions show up too, and the comparison can never disagree with what was exported.
/// </summary>
internal static partial class UndervoltSummary
{
    internal record Point(int Offset,bool Passed,double? Volts,double? Watts,double? Peak,double? Clock);
    internal record Summary(DateTime At,Point Baseline,List<Point> Steps,int? Recommended)
    {
        /// <summary>The measured step for an offset: the exact one, else the nearest milder passed step (conservative), else the nearest passed.</summary>
        internal Point? For(int offset)
        {
            var passed=Steps.Where(s=>s.Passed).ToList();
            return passed.FirstOrDefault(s=>s.Offset==offset)
                ??passed.Where(s=>s.Offset>offset).OrderBy(s=>s.Offset).FirstOrDefault()
                ??passed.OrderBy(s=>Math.Abs(s.Offset-offset)).FirstOrDefault();
        }
        internal IEnumerable<int> PassedOffsets=>Steps.Where(s=>s.Passed).Select(s=>s.Offset).OrderByDescending(o=>o);
    }

    internal static Summary? Latest()
    {
        foreach(var e in UndervoltHistory.Load())
            if(e.Kind=="Automatic finder"&&Parse(e.Report,e.At) is {} s)return s;
        return null;
    }

    internal static Summary? Parse(string report,DateTime at)
    {
        Point? baseline=null;
        var steps=new List<Point>();
        bool table=false;
        foreach(var raw in report.Split('\n'))
        {
            var line=raw.TrimEnd('\r');
            if(line.StartsWith("Offset\t")){table=true;continue;}
            if(!table)continue;
            if(line.Trim().Length==0){if(baseline!=null||steps.Count>0)table=false;continue;}
            var c=line.Split('\t');
            if(c.Length<6)continue;
            if(c[0].StartsWith("0"))
            {
                baseline=new(0,true,Num(c[2]),Num(c[3]),Num(c[4]),Num(c[5]));
                continue;
            }
            if(!int.TryParse(c[0].Trim().Replace('−','-'),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int o))continue;
            steps.Add(new(o,c[1].Trim()=="Passed",Num(c[2]),Num(c[3]),Num(c[4]),Num(c[5])));
        }
        if(baseline==null||steps.Count==0)return null;
        int? rec=null;
        var m=RecommendedRx().Match(report);
        if(m.Success)rec=int.Parse(m.Groups[1].Value.Replace('−','-'),CultureInfo.InvariantCulture);
        else if(report.Contains("Recommended: keep 0"))rec=0;
        return new(at,baseline,steps,rec);
    }

    /// <summary>The leading number of a cell such as "0.904 V (-12 mV)" or "3268 MHz"; null for "—".</summary>
    static double? Num(string cell)
    {
        var m=NumberRx().Match(cell.Trim());
        if(!m.Success)return null;
        return double.TryParse(m.Value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:null;
    }

    [GeneratedRegex(@"^-?\d+(?:[.,]\d+)?")] private static partial Regex NumberRx();
    [GeneratedRegex(@"Recommended(?: offset)?:\s*([-−]\d+)")] private static partial Regex RecommendedRx();
}
