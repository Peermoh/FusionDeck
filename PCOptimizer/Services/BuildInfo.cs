namespace PCOptimizer.Services;
public static class BuildInfo{
    public static string Version=>"v"+typeof(BuildInfo).Assembly.GetName().Version!.ToString(3);
    public static string Label=>"FusionDeck  "+Version+"   /   "+System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    public static string Location=>Environment.ProcessPath??"Executable location unavailable";
}