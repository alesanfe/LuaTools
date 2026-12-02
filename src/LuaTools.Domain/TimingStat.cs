namespace LuaTools.Domain;


public sealed record TimingStat(long Count, double TotalMs, double MinMs, double MaxMs)
{
    public double AvgMs => Count == 0 ? 0 : TotalMs / Count;
}
