namespace PCOptimizer.Services;

/// <summary>One measured 60-second run: peak temperature, average clock and load, and electrical averages.</summary>
internal readonly record struct TrialRun(double Peak,double Clock,double Load,double? Volts,double? Watts);

/// <summary>
/// Turns a baseline and a curve trial into plain answers: is it active, how much, what did it gain, is it safe, what next.
/// Differences smaller than normal run-to-run variation are reported as "no measurable change".
/// </summary>
internal static class TrialVerdict
{
    internal const double PowerNoiseW=1.0, PowerNoisePct=3.0, TempNoiseC=3.0, ClockNoisePct=1.0;

    internal record Answer(string Active,string Amount,string Benefit,string Safety,string Next,bool Measurable);

    internal static Answer Explain(int steps,TrialRun baseline,TrialRun trial,bool resetConfirmed)
    {
        string active=resetConfirmed
            ?$"No. Offset {steps} ran only during the 60-second test, then the CPU was reset to 0. Nothing is saved: your CPU is at stock settings now and after a restart."
            :$"Unconfirmed. The reset to 0 was not acknowledged. Restart Windows to be sure the CPU is back at stock.";

        string amount;
        if(baseline.Volts is double bv&&trial.Volts is double tv)
        {
            double mv=(tv-bv)*1000;
            amount=$"Requested core voltage {bv:0.000} V → {tv:0.000} V ({mv:+0;-0;0} mV, {100*(tv-bv)/bv:+0.0;-0.0;0.0}%).";
            if(steps<0&&mv<-0.5)amount+=$" About {Math.Abs(mv/steps):0.#} mV per step on this CPU.";
            else if(steps<0)amount+=" No voltage drop was seen; the offset is too small to show.";
        }
        else amount=$"Offset {steps} curve steps. Voltage was not measured, so the size of the change is unknown.";

        double dw=(trial.Watts??0)-(baseline.Watts??0), dt=trial.Peak-baseline.Peak, dc=100*(trial.Clock-baseline.Clock)/Math.Max(1,baseline.Clock);
        bool hasPower=baseline.Watts is >0&&trial.Watts!=null;
        double pct=hasPower?100*dw/baseline.Watts!.Value:0;
        bool powerReal=hasPower&&Math.Abs(dw)>=PowerNoiseW&&Math.Abs(pct)>=PowerNoisePct;
        bool tempReal=Math.Abs(dt)>=TempNoiseC, clockReal=Math.Abs(dc)>=ClockNoisePct;
        bool loadSimilar=Math.Abs(trial.Load-baseline.Load)<=5;
        var parts=new List<string>();
        if(hasPower)parts.Add($"power {dw:+0.0;-0.0;0.0} W ({pct:+0.0;-0.0;0.0}%)");
        parts.Add($"peak temperature {dt:+0;-0;0} °C");
        parts.Add($"clock {dc:+0.0;-0.0;0.0}%");
        string benefit=string.Join(", ",parts)+". ";
        bool measurable=loadSimilar&&(powerReal&&dw<0||tempReal&&dt<0||clockReal&&dc>0);
        if(!loadSimilar)benefit+="The load differed too much between the two runs to compare. Repeat both.";
        else if(measurable)
            benefit+=(powerReal&&dw<0?$"The CPU used {Math.Abs(dw):0.0} W less at the same work: less heat, quieter fans and a little more battery under load. ":"")
                    +(clockReal&&dc>0?"It also held a higher clock, so it can boost longer. ":"")
                    +(tempReal&&dt<0?$"It ran {Math.Abs(dt):0} °C cooler. ":"");
        else benefit+=$"All of these are within normal run-to-run variation (about {PowerNoiseW:0} W, {TempNoiseC:0} °C, {ClockNoisePct:0}% clock), so there is no measurable benefit at this offset.";

        string safety="No crash and no sustained clock drop during 60 seconds. That is a good sign, not proof. "+
            "Undervolting does not damage hardware; the risk is freezes, crashes or app errors, often at idle or light load, which can lose unsaved work. "+
            "Before keeping any offset, use the computer normally for a few days and run a long stress test.";
        if(trial.Clock<baseline.Clock*0.97)safety="The clock dropped during the trial. That can mean the CPU struggled at this offset. Go back to a smaller offset. "+safety;

        string next=steps>=0?"Choose a negative offset to test."
            :measurable?$"Offset {steps} helped. Try {Math.Max(-30,steps-5)} next; stop at the first crash, error or clock drop and then keep an offset 3 to 5 steps less negative than the one that failed."
            :steps>-5?$"Offsets this small cannot be measured. Try -5 next, then -10, -15 and so on. Many Ryzen 5000 laptop chips settle between −10 and −20, but every chip is different."
            :$"No measurable gain at {steps}. Try {Math.Max(-30,steps-5)}; if larger offsets also show nothing, this CPU may already run close to its best voltage.";
        return new(active,amount,benefit,safety,next,measurable);
    }
}
