using System.Diagnostics.Eventing.Reader;

namespace PCOptimizer.Services;

/// <summary>
/// Automatic undervolt finder: the offsets to try, how one step is judged, and the final recommendation.
/// Pure logic apart from the WHEA check, so it can be tested without hardware.
/// </summary>
internal static class AutoTune
{
    internal const int StepSize=5, Deepest=-30, Margin=3;

    internal record Step(int Offset,TrialRun Run,bool Passed,string Result);

    /// <summary>-5, -10 ... -30, stopping before an offset that crashed earlier.</summary>
    internal static List<int> Plan(int? unsafeOffset)
    {
        var list=new List<int>();
        for(int o=-StepSize;o>=Deepest;o-=StepSize)
        {
            if(unsafeOffset is int u&&o<=u)break;
            list.Add(o);
        }
        return list;
    }

    /// <summary>Judges one measured step. Null means it passed.</summary>
    internal static string? Failure(TrialRun baseline,TrialRun run,int wheaErrors)
    {
        if(wheaErrors>0)return $"Windows logged {wheaErrors} hardware error(s) (WHEA): a typical sign of too little voltage";
        if(run.Clock<baseline.Clock*0.97)return $"clock dropped {100*(1-run.Clock/baseline.Clock):0.0}% below baseline";
        return null;
    }

    internal record Recommendation(int Offset,string Summary);

    internal static Recommendation Recommend(TrialRun baseline,IReadOnlyList<Step> steps,string? stoppedBy,bool incomplete=false)
    {
        var passed=steps.Where(s=>s.Passed).ToList();
        // Ended by an error or by the user, not by instability: too little data for a verdict.
        if(incomplete)
            return new(0,$"The run ended early ({stoppedBy}) after testing {(steps.Count==0?"no offsets":string.Join(", ",steps.Select(s=>s.Offset)))}. "+
                "That is not enough to judge whether undervolting is worth it. Run the finder again; deeper offsets were not tested.");
        if(passed.Count==0)
            return new(0,steps.Count==0?"No offset was tested.":$"Even {steps[0].Offset} did not pass ({steps[0].Result}). Keep the CPU at 0 (stock).");

        if(passed.All(s=>s.Run.Watts==null))
            return new(0,"Power could not be measured during the passed offsets, so their benefit is unknown. Run the finder again.");
        // Power saved at similar load; ignore runs whose load differed too much to compare.
        double Saving(Step s)=>Math.Abs(s.Run.Load-baseline.Load)<=5&&s.Run.Watts is double w&&baseline.Watts is double b?b-w:0;
        var best=passed.MaxBy(Saving)!;
        double bestSaving=Saving(best);
        bool measurable=bestSaving>=TrialVerdict.PowerNoiseW&&baseline.Watts is double bw&&bestSaving/bw*100>=TrialVerdict.PowerNoisePct;
        var lastPassed=passed.Min(s=>s.Offset);

        if(!measurable)
            return new(0,$"Offsets down to {lastPassed} were stable for 60 s but saved no measurable power (best {bestSaving:0.0} W). Undervolting is not worth it on this CPU at these settings; keep 0.");

        // Prefer the mildest offset that already gives 80% of the best saving: deeper offsets add risk, not benefit.
        var enough=passed.Where(s=>Saving(s)>=0.8*bestSaving).MaxBy(s=>s.Offset)!;
        int pick=Math.Min(0,Math.Max(enough.Offset,lastPassed+Margin));
        string why=enough.Offset>lastPassed+Margin
            ?$"{enough.Offset} already gives most of the benefit ({Saving(enough):0.0} W of {bestSaving:0.0} W); going deeper adds risk without much gain."
            :$"{lastPassed} was the deepest stable offset; {Margin} steps are kept back as a safety margin.";
        string stop=stoppedBy==null?$"All planned offsets down to {lastPassed} passed.":$"Stopped: {stoppedBy}.";
        return new(pick,$"{stop} Recommended offset: {pick}. {why} Expected saving up to about {Saving(enough):0.0} W under full load. "+
            "This is from 60-second tests only: use it for a few days and run a long stress test before trusting it. FusionDeck does not keep offsets applied; set it in your tuning tool when you are sure.");
    }

    /// <summary>Corrected or fatal CPU errors logged by Windows since <paramref name="sinceUtc"/>.</summary>
    internal static int WheaErrorsSince(DateTime sinceUtc)
    {
        try
        {
            string since=sinceUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var query=new EventLogQuery("System",PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and TimeCreated[@SystemTime>='{since}']]]");
            using var reader=new EventLogReader(query);
            int n=0;
            for(var e=reader.ReadEvent();e!=null&&n<100;e=reader.ReadEvent()){using(e)n++;}
            return n;
        }
        catch{return 0;}
    }
}
